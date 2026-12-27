using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

using Edvaniq.Services.Content.Domain;
using Edvaniq.Services.Content.Infrastructure.Files;
using Edvaniq.Services.Content.IntegrationTests;
using Edvaniq.SharedKernel;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using static Edvaniq.EventFlowTests.FlowSteps;

namespace Edvaniq.EventFlowTests;

// #334, #588, #589: from the invite code to the first session, over the web host like a browser.
[Collection(FlowCollection.Name)]
public sealed class MaterialFlowTests(FlowServices services, BrowserServices browsers) : IClassFixture<BrowserServices>, IDisposable
{
    private const string PdfText =
        "Osmose im Blatt bringt Wasser durch die Membran in die Zelle. Die Zelle nimmt so lange Wasser auf, bis der Druck innen zu hoch wird.";

    private readonly FlowSteps steps = new(services);

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public void Dispose() => steps.Dispose();

    [Fact]
    public async Task MaterialFlow_RegistrationToFirstSession()
    {
        using var browser = browsers.CreateBrowser();
        var email = NewEmail();
        using (var registered = await BrowserServices.RegisterAsync(browser, email, await browsers.CreateInviteCodeAsync(Cancel), Cancel))
        {
            Assert.Equal(HttpStatusCode.Accepted, registered.StatusCode);
        }

        using (var early = await BrowserServices.LoginAsync(browser, email, Cancel))
        {
            Assert.Equal(HttpStatusCode.Forbidden, early.StatusCode);
            Assert.Equal("unconfirmed", (await JsonAsync(early)).GetProperty("code").GetString());
        }

        await ConfirmAsync(browser, email);
        await LoginAsync(browser, email);

        var goal = await CreateGoalAsync(browser);
        var pdf = await UploadAsync(browser, goal, "Osmose.pdf", TestPdfs.OneColumn([PdfText]).Pdf);
        var text = await PasteAsync(browser, goal);
        await PasteAgainAsync(browser, goal, text);
        await ReadFileAsync(pdf);
        await steps.AnalyzeAsync(pdf, Cancel);
        await steps.AnalyzeAsync(text, Cancel);

        var documents = await DocumentsAsync(browser);
        Assert.Equal(new[] { pdf, text }.Order(), documents.Keys.Order());
        Assert.All(documents.Values, document => Assert.Equal("Ready", document.GetProperty("status").GetString()));

        var topics = await TopicsAsync(browser);
        Assert.All(topics, topic => Assert.Equal(goal, topic.GetProperty("learningGoalId").GetGuid()));
        Assert.Equal("Osmose im Blatt", Assert.Single(topics, topic => DocumentOf(topic) == pdf).GetProperty("name").GetString());
        var pasted = topics.Where(topic => DocumentOf(topic) == text).ToList();
        Assert.Equal(["Photosynthese", "Zellatmung"], pasted.Select(topic => topic.GetProperty("name").GetString()));
        Assert.Equal(
            ["Lichtreaktion", "Calvin-Zyklus"],
            pasted[0].GetProperty("subtopics").EnumerateArray().Select(topic => topic.GetProperty("name").GetString()));

        var renamed = pasted[1].GetProperty("id").GetGuid();
        using (var patched = await browser.PatchAsJsonAsync($"/api/knowledge/topics/{renamed}", new { name = "Atmung der Zelle" }, Cancel))
        {
            Assert.Equal(HttpStatusCode.OK, patched.StatusCode);
        }

        var after = await TopicsAsync(browser);
        Assert.Equal(topics.Count, after.Count);
        Assert.Equal("Atmung der Zelle", after.Single(topic => topic.GetProperty("id").GetGuid() == renamed).GetProperty("name").GetString());

        await LearnAsync(browser, await ReadyToLearnAsync(goal));
    }

    [Fact]
    public async Task ExamMovedClose_EndsThePlanBeforeIt()
    {
        using var browser = await browsers.SignedInAsync(Cancel);
        var today = StudyDay.Of(DateTime.UtcNow);
        var goal = await CreatedAsync(await browser.PostAsJsonAsync("/api/planning/learning-goals", Exam(today.AddDays(30)), Cancel));
        await steps.AnalyzeAsync(await PasteAsync(browser, goal), Cancel);
        await ReadyToLearnAsync(goal);
        var close = today.AddDays(3);
        var before = await WeekAsync(browser);
        Assert.Equal(7, before.Count);
        Assert.Contains(before, day => day.StudyDay >= close && day.Blocks.Count > 0);

        using (var edited = await browser.PutAsJsonAsync($"/api/planning/learning-goals/{goal}", Exam(close), Cancel))
        {
            Assert.Equal(HttpStatusCode.OK, edited.StatusCode);
        }

        // Counted from the plan's own first day, 04:00 may pass on the way
        var after = await WeekAsync(browser);
        var first = after[0].StudyDay;
        Assert.Equal(Enumerable.Range(0, close.DayNumber - first.DayNumber).Select(first.AddDays), after.Select(day => day.StudyDay));
        Assert.All(after, day => Assert.NotEmpty(day.Blocks));
        var plan = await browser.GetFromJsonAsync<JsonElement>("/api/planning/plan/today", Cancel);
        Assert.Equal($"{close:yyyy-MM-dd}", plan.GetProperty("examDate").GetString());
    }

    [Fact]
    public async Task RegistrationWithoutCode_IsRefused_AndLeavesNoAccount()
    {
        using var browser = browsers.CreateBrowser();
        var email = NewEmail();
        var before = browsers.QueryIdentity(db => (db.Accounts.Count(), db.OutgoingMails.Count()));

        using var refused = await BrowserServices.RegisterAsync(browser, email, inviteCode: null, Cancel);

        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Equal("invite_missing", (await JsonAsync(refused)).GetProperty("code").GetString());
        Assert.Equal(before, browsers.QueryIdentity(db => (db.Accounts.Count(), db.OutgoingMails.Count())));
        using var login = await BrowserServices.LoginAsync(browser, email, Cancel);
        Assert.Equal(HttpStatusCode.Unauthorized, login.StatusCode);
    }

    [Fact]
    public async Task ScannedPdf_FailsWithTheHint_AndBringsNoTopics()
    {
        using var browser = await browsers.SignedInAsync(Cancel);
        var goal = await CreateGoalAsync(browser);
        var scan = await UploadAsync(browser, goal, "Scan.pdf", TestPdfs.Scan("- 1 -\n- 2 -"));

        await ReadFileAsync(scan);

        var document = (await DocumentsAsync(browser))[scan];
        Assert.Equal("Failed", document.GetProperty("status").GetString());
        Assert.Equal("NoText", document.GetProperty("failureCode").GetString());
        Assert.Equal(Document.NoTextInFile, document.GetProperty("failureReason").GetString());
        Assert.Empty(await TopicsAsync(browser));
    }

    [Fact]
    public async Task UsedUpDailyPages_RefuseTheUpload_AndStoreNothing()
    {
        // a run across the reset at 04:00 gets one more try
        if (!await RunAsync())
        {
            Assert.True(await RunAsync(), "Two runs in a row crossed the start of a study day.");
        }

        async Task<bool> RunAsync()
        {
            using var browser = await browsers.SignedInAsync(Cancel);
            var goal = await CreateGoalAsync(browser);
            var pasted = await PasteAsync(browser, goal);
            var now = DateTime.UtcNow;
            UseUpPages(pasted, now);

            using var form = FileForm("Osmose.pdf", TestPdfs.OneColumn([PdfText]).Pdf);
            using var refused = await browser.PostAsync(UploadPath(goal), form, Cancel);
            if (StudyDay.Of(DateTime.UtcNow) != StudyDay.Of(now))
            {
                return false;
            }

            Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
            var problem = await JsonAsync(refused);
            Assert.Equal(PageQuota.UsedUp(now), problem.GetProperty("title").GetString());
            Assert.Equal(StudyDay.NextStartUtc(now), problem.GetProperty("resetsAt").GetDateTime());
            Assert.Equal([pasted], (await DocumentsAsync(browser)).Keys);
            return true;
        }
    }

    private static string NewEmail() => $"flow-{Guid.NewGuid():N}@edvaniq.test";

    private async Task ConfirmAsync(HttpClient browser, string email)
    {
        var token = await browsers.ConfirmationTokenAsync(email, Cancel);
        using var confirmed = await browser.PostAsJsonAsync("/api/identity/accounts/confirmations", new { token }, Cancel);
        Assert.Equal(HttpStatusCode.NoContent, confirmed.StatusCode);
    }

    private static async Task LoginAsync(HttpClient browser, string email)
    {
        using var login = await BrowserServices.LoginAsync(browser, email, Cancel);
        Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);
    }

    private static async Task<Guid> CreateGoalAsync(HttpClient browser) =>
        await CreatedAsync(await browser.PostAsJsonAsync("/api/planning/learning-goals", new { kind = "FreeLearning", name = "Biologie" }, Cancel));

    private static async Task<Guid> PasteAsync(HttpClient browser, Guid goal) =>
        await CreatedAsync(await browser.PostAsJsonAsync(
            "/api/content/documents", new { text = Text, learningGoalId = goal, confirmation = "material-1" }, Cancel));

    private static async Task PasteAgainAsync(HttpClient browser, Guid goal, Guid existing)
    {
        using var refused = await browser.PostAsJsonAsync(
            "/api/content/documents", new { text = Text, learningGoalId = goal, confirmation = "material-1" }, Cancel);
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        var problem = await JsonAsync(refused);
        Assert.Equal("duplicate_material", problem.GetProperty("code").GetString());
        Assert.Equal("Dieses Material hast du in diesem Lernziel schon.", problem.GetProperty("title").GetString());
        Assert.Equal(existing, problem.GetProperty("documentId").GetGuid());
    }

    private static object Exam(DateOnly day) => new
    {
        kind = "ExamPreparation",
        name = "Biologie",
        examType = "Schulaufgabe",
        examDate = $"{day:yyyy-MM-dd}",
        level = "MiddleSecondary",
        outputLanguage = "de",
    };

    private static async Task<List<Day>> WeekAsync(HttpClient browser) =>
        (await browser.GetFromJsonAsync<Week>("/api/planning/plan/week", Cancel))!.Days;

    // Waits until every service knows the topics and their questions, gives the user
    private async Task<string> ReadyToLearnAsync(Guid goal)
    {
        var user = services.QueryPlanning(db => db.LearningGoals.IgnoreQueryFilters().Single(item => item.Id == goal).OwnerId);
        var topics = services.QueryKnowledge(db => db.Topics.IgnoreQueryFilters().Count(topic => topic.OwnerId == user));
        await WaitForAsync(() => Task.FromResult(steps.QuestionTopics(user).Count == topics), "Assessment did not take the questions of every topic over.");
        foreach (var receiver in services.Receivers)
        {
            await WaitForAsync(() => Task.FromResult(receiver.KnownTopics(user).Count == topics), $"{receiver} did not take the topics over.");
        }

        return user;
    }

    // The first block of today's plan, every check question right
    private async Task LearnAsync(HttpClient browser, string user)
    {
        const string sessions = "/api/planning/sessions";
        var block = (await TodayAsync(browser)).Blocks.First(entry => entry.Kind == "learn");
        var session = await SendAsync(browser, sessions, new { blockId = block.Id }, HttpStatusCode.Created, Cancel);
        var path = $"{sessions}/{session.GetProperty("id").GetGuid()}";
        await SendAsync(browser, $"{path}/advance", new { step = session.GetProperty("steps").GetArrayLength() - 1 }, HttpStatusCode.OK, Cancel);

        var check = await SendAsync(
            browser, "/api/assessment/check-questions", new { topicId = block.TopicId, sessionId = session.GetProperty("id").GetGuid() }, HttpStatusCode.OK, Cancel);
        Assert.Equal("ready", check.GetProperty("status").GetString());
        var questions = check.GetProperty("questions").EnumerateArray().Select(question => question.GetProperty("id").GetGuid()).ToList();
        Assert.NotEmpty(questions);
        foreach (var question in questions)
        {
            await steps.AnswerAttemptRightAsync(browser, question, Cancel, "/api/assessment/attempts");
        }

        await SendAsync(browser, $"{path}/complete", new { }, HttpStatusCode.OK, Cancel);
        await WaitForAsync(
            () => Task.FromResult(services.QueryLearningEngine(db => db.LearningRecords.IgnoreQueryFilters().Count(record => record.OwnerId == user)) == questions.Count),
            "LearningEngine never got the answers.");
        JsonElement result = default;
        await WaitForAsync(
            async () =>
            {
                result = await browser.GetFromJsonAsync<JsonElement>($"{path}/result", Cancel);
                return result.GetProperty("complete").GetBoolean();
            },
            "The session's result never got complete.");
        Assert.Equal("completed", result.GetProperty("outcome").GetString());
        Assert.Equal((questions.Count, 0), (result.GetProperty("correct").GetInt32(), result.GetProperty("wrong").GetInt32()));
        Assert.True((await TodayAsync(browser)).Blocks.Single(entry => entry.Id == block.Id).Done);
    }

    private static async Task<Plan> TodayAsync(HttpClient browser) =>
        (await browser.GetFromJsonAsync<Plan>("/api/planning/plan/today", Cancel))!;

    private static async Task<Guid> UploadAsync(HttpClient browser, Guid goal, string name, byte[] pdf)
    {
        using var form = FileForm(name, pdf);
        return await CreatedAsync(await browser.PostAsync(UploadPath(goal), form, Cancel));
    }

    private static string UploadPath(Guid goal) => $"/api/content/documents/files?learningGoalId={goal}&confirmation=material-1";

    private static MultipartFormDataContent FileForm(string name, byte[] pdf)
    {
        var file = new ByteArrayContent(pdf);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
        return new MultipartFormDataContent { { file, "file", name } };
    }

    private static async Task<Guid> CreatedAsync(HttpResponseMessage response)
    {
        using (response)
        {
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            return (await JsonAsync(response)).GetProperty("id").GetGuid();
        }
    }

    private async Task ReadFileAsync(Guid documentId)
    {
        var reader = ReadingProcess.Reader(services.Content.Services.GetRequiredService<FileStore>());
        await ActivatorUtilities.CreateInstance<FileTextExtractor>(services.Content.Services, reader).ReadAsync(documentId, Cancel);
    }

    private void UseUpPages(Guid documentId, DateTime now) =>
        services.QueryContent(db =>
        {
            var document = db.Documents.IgnoreQueryFilters().Single(entry => entry.Id == documentId);
            db.PageCharges.Add(PageCharge.For(document, PageQuota.DefaultPagesPerDay, now));
            return db.SaveChanges();
        });

    private static async Task<Dictionary<Guid, JsonElement>> DocumentsAsync(HttpClient browser) =>
        (await browser.GetFromJsonAsync<List<JsonElement>>("/api/content/documents", Cancel))!
            .ToDictionary(document => document.GetProperty("id").GetGuid());

    private static async Task<List<JsonElement>> TopicsAsync(HttpClient browser) =>
        (await browser.GetFromJsonAsync<List<JsonElement>>("/api/knowledge/topics", Cancel))!;

    private static Guid? DocumentOf(JsonElement topic) =>
        topic.GetProperty("documentId") is { ValueKind: JsonValueKind.String } id ? id.GetGuid() : null;

    private static Task<JsonElement> JsonAsync(HttpResponseMessage response) => response.Content.ReadFromJsonAsync<JsonElement>(Cancel);

    private sealed record Week(List<Day> Days);

    private sealed record Day(DateOnly StudyDay, List<PlannedBlock> Blocks);
}