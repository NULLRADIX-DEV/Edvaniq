using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

using Edvaniq.BuildingBlocks.Messaging;
using Edvaniq.Services.Content.Infrastructure.Files;
using Edvaniq.Services.Content.IntegrationTests;
using Edvaniq.Services.Identity.Contracts;
using Edvaniq.Testing;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using static Edvaniq.EventFlowTests.FlowSteps;

namespace Edvaniq.EventFlowTests;

// #544: two accounts with the whole core flow, one deletes a document, a goal and then itself
[Collection(FlowCollection.Name)]
public sealed class DeletionCascadeFlowTests(FlowServices services, BrowserServices browsers) : IClassFixture<BrowserServices>, IDisposable
{
    // No way through the app fills these
    private static readonly string[] OutOfReach =
    [
        // the template's example
        "ExampleItem",

        // only comes with answers older than a year
        "MasteryCarry",
    ];

    // Only a deletion writes these
    private static readonly string[] Markers = ["DeletedDocument", "DeletedLearningGoal", "DeletedTopic", "DefaultGoalDeletions"];

    // Names no document, fill a new table below or list it with a reason
    private static readonly string[] WithoutDocument =
    [
        .. OutOfReach, .. Markers,

        // belong to the learning goal
        "LearningGoal", "TopicsSnapshot", "TopicSet", "TopicOutline", "DemoGoal",

        // only for learning texts, never for a file
        "Lesson",

        // belongs to the account
        "DailyBudgetSetting", "PlanMemory",
    ];

    private static readonly string[] WithoutGoal = [.. OutOfReach, .. Markers, "DailyBudgetSetting"];

    // Used quota, AI cost, markers and team decisions stay, see docs/decisions/deletion.md
    private static readonly string[] OutliveBoth =
        ["PageCharge", "GenerationCharge", "AiAttempt", "ReportDecision", "DeletedDocument", "DeletedTopic"];

    // Ended sessions stay for their result
    private static readonly string[] OutliveDocument = [.. OutliveBoth, "Session"];

    // The time of the last state, and what makes a running analysis lose
    private static readonly string[] OutliveGoal = [.. OutliveBoth, "DeletedLearningGoal", "TopicsSnapshot", "TopicSet"];

    private readonly FlowSteps steps = new(services);

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public void Dispose() => steps.Dispose();

    [Fact(Timeout = 420_000)]
    public async Task DocumentGoalAndAccount_LeaveNothingInAnyService_AndTheOtherUserKeepsEveryRow()
    {
        using var alice = await SignUpAsync();
        using var bob = await SignUpAsync();
        var (goal, laterGoal) = (alice.Goal, await CreateGoalAsync(alice.Browser, "Genetik"));
        var document = await LearnAsync(
            alice,
            goal,
            "Osmose ist der Weg des Wassers durch eine Membran. Das Wasser fliesst dabei von selbst.",
            "Diffusion ist die Verteilung von Teilchen im Raum. Die Teilchen bewegen sich dabei von selbst.");
        await LearnAsync(alice, laterGoal, "Vererbung ist die Weitergabe von Genen an Kinder. Die Gene kommen von beiden Eltern.");
        await LearnAsync(bob, bob.Goal, "Osmose ist der Weg des Wassers durch eine Membran. Das Wasser fliesst dabei von selbst.");
        await FinishGoalAsync(alice, goal);
        await FinishGoalAsync(alice, laterGoal);
        await FinishGoalAsync(bob, bob.Goal);
        await CreateDemoAsync(alice, goal);
        await CreateDemoAsync(bob, bob.Goal);
        await QuietAsync(alice, bob);
        var ofBob = RowsOf(bob);
        AssertFilled("Bob's data", ofBob, [.. OutOfReach, .. Markers]);
        AssertFiles(ofBob, ofBob);

        await DeleteAsync(alice, document, $"/api/content/documents/{document}?deleteOwnCards=true", WithoutDocument, OutliveDocument);
        AssertUnchanged(ofBob, RowsOf(bob));

        await DeleteAsync(alice, goal, $"/api/planning/learning-goals/{goal}?deleteOwnCards=true", WithoutGoal, OutliveGoal);
        await services.HeardOfDeletedGoalAsync(goal);
        AssertUnchanged(ofBob, RowsOf(bob));

        await CreateDemoAsync(alice, laterGoal);
        await QuietAsync(alice, bob);
        var ofAlice = RowsOf(alice);
        AssertFilled("Alice's data before the account goes", ofAlice, OutOfReach);
        AssertExports(alice, bob, ofAlice);

        await browsers.DeleteOwnAccountAsync(alice.Browser, Cancel);
        await FlowServices.WaitForAsync(
            () => Task.FromResult(RowsOf(alice).Count == 0), () => Listed("Left of the deleted account", RowsOf(alice).Select(row => row.Name)), FlowSteps.Timeout);
        AssertFiles(ofAlice, []);
        AssertUnchanged(ofBob, RowsOf(bob));
        AssertAccounts(alice, bob);

        // Once more, and for an id that only starts like Bob's
        await HandledEverywhereAsync(TestContext.Current.CancellationToken, new UserDeleted(alice.Id), new UserDeleted(bob.Id[..^1]));
        Assert.Empty(RowsOf(alice).Select(row => row.Name));
        AssertUnchanged(ofBob, RowsOf(bob));
        AssertFiles(ofBob, RowsOf(bob));
        Assert.NotEmpty((await bob.Browser.GetFromJsonAsync<List<JsonElement>>("/api/content/documents", Cancel))!);
    }

    // Waits until nothing names the thing or what hung on it
    private async Task DeleteAsync(User user, Guid id, string path, string[] unrelated, string[] outlive)
    {
        var before = RowsOf(user);
        AssertFilled($"What hangs on {path}", Dependents(before, id, []).Rows, unrelated);
        var (rows, ids) = Dependents(before, id, outlive);

        using (var response = await user.Browser.DeleteAsync(path, Cancel))
        {
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        }

        List<string> Left() => [.. RowsOf(user).Where(row => !outlive.Contains(row.Table) && Names(row, ids)).Select(row => row.Name)];
        await FlowServices.WaitForAsync(() => Task.FromResult(Left().Count == 0), () => Listed($"Left after {path}", Left()), TimeSpan.FromSeconds(90));

        var after = RowsOf(user);
        var lost = before.Except(rows).Select(row => row.Name).Except(after.Select(row => row.Name)).ToList();
        Assert.True(lost.Count == 0, Listed($"Gone with {path} without belonging to it", lost));
        AssertFiles(before, after);
    }

    // Follows the ids from row to row, a row that stays passes nothing on
    private static (List<OwnedRow> Rows, HashSet<string> Ids) Dependents(List<OwnedRow> all, Guid id, string[] outlive)
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { $"{id}" };
        var found = new List<OwnedRow>();
        var open = all.ToList();
        while (open.Where(row => Names(row, ids)).ToList() is { Count: > 0 } next)
        {
            found.AddRange(next);
            open = [.. open.Except(next)];
            ids.UnionWith(next.Where(row => !outlive.Contains(row.Table)).SelectMany(OwnIds));
        }

        return (found, ids);
    }

    // A document also takes its file along
    private static IEnumerable<string> OwnIds(OwnedRow row) =>
        new[] { "Id", "FileId" }.Select(name => row.Values.GetValueOrDefault(name)).OfType<string>().Where(value => Guid.TryParse(value, out _));

    // A review lists topics of every goal but belongs to its session alone
    private static bool Names(OwnedRow row, HashSet<string> ids)
    {
        var text = row.Table == "Review" ? row.Values["SessionId"] ?? "" : row.Text;
        return ids.Any(id => text.Contains(id, StringComparison.OrdinalIgnoreCase));
    }

    private void AssertFilled(string what, List<OwnedRow> rows, string[] empty)
    {
        var filled = rows.Select(row => (row.Service, row.Table)).ToHashSet();
        var missing = OwnedData.Tables(services).Where(table => !filled.Contains(table) && !empty.Contains(table.Table)).ToList();
        Assert.True(missing.Count == 0, Listed($"{what} has no row in these tables, fill them in this test or list them with a reason", missing.Select(table => $"{table.Service} {table.Table}")));
        var listed = filled.Where(table => empty.Contains(table.Table)).ToList();
        Assert.True(listed.Count == 0, Listed($"{what} has rows in tables listed as empty", listed.Select(table => $"{table.Service} {table.Table}")));
    }

    private static void AssertUnchanged(List<OwnedRow> before, List<OwnedRow> after)
    {
        var (old, now) = (before.ToDictionary(row => row.Name, row => row.Text), after.ToDictionary(row => row.Name, row => row.Text));
        var changes = old.Keys.Except(now.Keys).Select(name => $"gone: {name}")
            .Concat(now.Keys.Except(old.Keys).Select(name => $"new: {name}"))
            .Concat(old.Keys.Intersect(now.Keys).Where(name => old[name] != now[name]).Select(name => $"changed: {name}"))
            .ToList();
        Assert.True(changes.Count == 0, Listed("The other user's rows", changes));
    }

    // A file is on the disk exactly as long as its row
    private void AssertFiles(List<OwnedRow> before, List<OwnedRow> after)
    {
        static HashSet<Guid> FilesOf(List<OwnedRow> rows) => [.. rows.Where(row => row.Table == "StoredFile").Select(row => Guid.Parse(row.Values["Id"]!))];
        var store = services.Content.Services.GetRequiredService<FileStore>();
        var (files, kept) = (FilesOf(before), FilesOf(after));
        Assert.NotEmpty(files);
        Assert.All(files, file => Assert.Equal(kept.Contains(file), File.Exists(store.PathOf(file))));
    }

    // #573: the export has all of Alice's rows and nothing of Bob's
    private void AssertExports(User alice, User bob, List<OwnedRow> rows)
    {
        var exports = new Dictionary<string, UserExport>
        {
            ["planning"] = UserExport.Of(services.Planning.Services, alice.Id),
            ["content"] = UserExport.Of(services.Content.Services, alice.Id),
            ["knowledge"] = UserExport.Of(services.Knowledge.Services, alice.Id),
            ["assessment"] = UserExport.Of(services.Assessment.Services, alice.Id),
            ["learningengine"] = UserExport.Of(services.LearningEngine.Services, alice.Id),
            ["flashcards"] = UserExport.Of(services.Flashcards.Services, alice.Id),
        };
        Assert.All(exports, export =>
        {
            Assert.Equal(rows.Count(row => row.Service == export.Key), export.Value.Rows.Values.Sum());
            Assert.Equal([alice.Id], export.Value.Owners);
            Assert.DoesNotContain(bob.Id, export.Value.Json + export.Value.Html, StringComparison.Ordinal);
        });
    }

    // Identity keeps the operation until every service has confirmed
    private void AssertAccounts(User alice, User bob)
    {
        Assert.Equal(
            ["DeletionOperation", "OutboxMessage"],
            browsers.QueryIdentity(db => OwnedData.Naming(db, alice.Id)).Select(row => row.Table).Order(StringComparer.Ordinal));
        Assert.Contains("Account", browsers.QueryIdentity(db => OwnedData.Naming(db, bob.Id)).Select(row => row.Table));
    }

    private async Task HandledEverywhereAsync(CancellationToken cancellationToken, params UserDeleted[] events)
    {
        foreach (var deleted in events)
        {
            var id = Guid.NewGuid();
            await services.Broker.PublishAsync(
                new OutgoingMessage(EventRoute.For(typeof(UserDeleted)).Subject, id, JsonSerializer.Serialize(deleted, JsonSerializerOptions.Web)),
                cancellationToken);
            Dictionary<string, bool> Handled() => OwnedData.InEach(services, db => db.Set<InboxMessage>().Any(entry => entry.MessageId == id));
            await FlowServices.WaitForAsync(
                () => Task.FromResult(Handled().Values.All(handled => handled)),
                () => Listed("Did not handle the repeated deletion", Handled().Where(service => !service.Value).Select(service => service.Key)),
                FlowSteps.Timeout);
        }
    }

    private async Task<User> SignUpAsync()
    {
        var browser = await browsers.SignedInAsync(Cancel);
        var goal = await CreateGoalAsync(browser, "Biologie");
        var id = services.QueryPlanning(db => db.LearningGoals.IgnoreQueryFilters().Single(item => item.Id == goal).OwnerId);
        var user = new User(browser, id, TestTokens.Create(id), goal);

        // Room for every topic today
        using var planning = Client(services.Planning.CreateClient(), user.Token);
        using var budget = await planning.PutAsJsonAsync("/daily-budget", Enum.GetNames<DayOfWeek>().ToDictionary(day => day, _ => 240), Cancel);
        Assert.Equal(HttpStatusCode.OK, budget.StatusCode);
        return user;
    }

    private static async Task<Guid> CreateGoalAsync(HttpClient browser, string name) =>
        (await SendAsync(browser, "/api/planning/learning-goals", new { kind = "FreeLearning", name }, HttpStatusCode.Created, Cancel)).GetProperty("id").GetGuid();

    // Files with one topic each, and everything a user can do with them, gives the first one
    private async Task<Guid> LearnAsync(User user, Guid goal, params string[] texts)
    {
        // all of them before the first session, what comes later isn't planned for today
        var added = new List<(Guid Document, Guid Topic)>();
        foreach (var text in texts)
        {
            added.Add(await AddAsync(user, goal, text));
        }

        foreach (var (_, topic) in added)
        {
            await UseAsync(user, topic);
        }

        return added[0].Document;
    }

    private async Task<(Guid Document, Guid Topic)> AddAsync(User user, Guid goal, string text)
    {
        var document = await UploadAsync(user, goal, text);
        var topic = services.QueryKnowledge(db => db.Topics.IgnoreQueryFilters().Single(item => item.DocumentId == document)).Id;
        await FlowServices.WaitForAsync(
            () => Task.FromResult(steps.QuestionTopics(user.Id).Contains(topic)),
            () => $"Assessment did not take the questions over. {services.QuestionsOf(document, user.Id)}",
            FlowSteps.Timeout);
        await WaitForAsync(() => Task.FromResult(CardsOf(topic).Count > 0), "Flashcards did not take the cards over.");
        foreach (var receiver in services.Receivers)
        {
            await WaitForAsync(() => Task.FromResult(receiver.KnownTopics(user.Id).Contains(topic)), $"{receiver} did not take the topic over.");
        }

        // Before the first answer, later it is locked
        using var learningEngine = Client(services.LearningEngine.CreateClient(), user.Token);
        using var rated = await learningEngine.PutAsJsonAsync("/self-assessments", new { ratings = new[] { new { topicId = topic, rating = 3 } } }, Cancel);
        Assert.Equal(HttpStatusCode.OK, rated.StatusCode);
        return (document, topic);
    }

    private async Task UseAsync(User user, Guid topic)
    {
        var answer = await PassSessionAsync(user, topic);
        var card = await UseCardsAsync(user, topic);
        await WriteForTopicAsync(user, topic);
        var question = services.QueryAssessment(db => db.Attempts.IgnoreQueryFilters().Single(attempt => attempt.Id == answer).QuestionId);
        await ReportAsync(user, topic, question, card);
        await WaitForAsync(
            () => Task.FromResult(services.QueryLearningEngine(db =>
                db.LearningRecords.IgnoreQueryFilters().Any(record => record.AnswerId == answer)
                && db.LearningRecords.IgnoreQueryFilters().Any(record => record.ItemId == card)
                && db.TopicIntroductions.IgnoreQueryFilters().Any(entry => entry.TopicId == topic)
                && db.FlaggedItems.IgnoreQueryFilters().Count(item => item.TopicId == topic && item.ReleasedAt != null) == 2)),
            "LearningEngine did not take the answers, the introduction or the reports over.");
    }

    private async Task<Guid> UploadAsync(User user, Guid goal, string text)
    {
        using var file = new ByteArrayContent(TestPdfs.OneColumn([text]).Pdf);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
        using var form = new MultipartFormDataContent { { file, "file", "Biologie.pdf" } };
        using var uploaded = await user.Browser.PostAsync($"/api/content/documents/files?learningGoalId={goal}&confirmation=material-1", form, Cancel);
        Assert.Equal(HttpStatusCode.Created, uploaded.StatusCode);
        var document = (await uploaded.Content.ReadFromJsonAsync<JsonElement>(Cancel)).GetProperty("id").GetGuid();
        var reader = ReadingProcess.Reader(services.Content.Services.GetRequiredService<FileStore>());
        await ActivatorUtilities.CreateInstance<FileTextExtractor>(services.Content.Services, reader).ReadAsync(document, Cancel);
        await steps.AnalyzeAsync(document, Cancel);
        return document;
    }

    // Gives the last answer
    private async Task<Guid> PassSessionAsync(User user, Guid topic)
    {
        Guid? block = null;
        await WaitForAsync(
            async () => (block = (await steps.PlanAsync(user.Token, Cancel)).Blocks
                .FirstOrDefault(entry => entry.TopicId == topic && entry.Kind == "learn" && !entry.Done)?.Id) is not null,
            "Today's plan has no block for the topic.");
        using var planning = Client(services.Planning.CreateClient(), user.Token);
        using var assessment = Client(services.Assessment.CreateClient(), user.Token);
        var session = await SendAsync(planning, "/sessions", new { blockId = block }, HttpStatusCode.Created, Cancel);
        var id = session.GetProperty("id").GetGuid();
        for (var step = 1; step < session.GetProperty("steps").GetArrayLength(); step++)
        {
            await SendAsync(planning, $"/sessions/{id}/advance", new { step }, HttpStatusCode.OK, Cancel);
        }

        var answer = await steps.AnswerCheckQuestionsRightAsync(user.Token, topic, id, Cancel);
        await SendAsync(assessment, "/quizzes", new { topicId = topic, blockId = block, size = 3 }, HttpStatusCode.OK, Cancel);
        await SendAsync(planning, $"/sessions/{id}/complete", new { }, HttpStatusCode.OK, Cancel);
        return answer;
    }

    // One card of the user's own and a review, gives the reviewed one
    private async Task<Guid> UseCardsAsync(User user, Guid topic)
    {
        var card = CardsOf(topic)[0];
        using var flashcards = Client(services.Flashcards.CreateClient(), user.Token);
        await SendAsync(flashcards, "/cards", new { topicId = topic, front = "Eigene Frage", back = "Eigene Antwort" }, HttpStatusCode.Created, Cancel);
        await SendAsync(flashcards, $"/cards/{card}/reviews", new { number = 1, rating = "good", responseTimeMs = 3000 }, HttpStatusCode.OK, Cancel);
        return card;
    }

    private async Task WriteForTopicAsync(User user, Guid topic)
    {
        var cards = CardsOf(topic).Count;
        using var content = Client(services.Content.CreateClient(), user.Token);
        foreach (var path in new[] { $"/topics/{topic}/summaries/short", $"/topics/{topic}/cards" })
        {
            using var requested = await content.PostAsync(path, null, Cancel);
            Assert.Equal(HttpStatusCode.Accepted, requested.StatusCode);
        }

        await steps.WriteSummariesAsync(Cancel);
        await steps.WriteCardsAsync(Cancel);
        await WaitForAsync(() => Task.FromResult(CardsOf(topic).Count > cards), "Flashcards did not take the requested cards over.");
    }

    // Reported by the user, released by the team
    private async Task ReportAsync(User user, Guid topic, Guid question, Guid card)
    {
        foreach (var (service, path) in new[]
        {
            (services.Assessment.CreateClient(), $"/questions/{question}/flag"),
            (services.Flashcards.CreateClient(), $"/cards/{card}/flag"),
            (services.Content.CreateClient(), $"/topics/{topic}/summaries/short/flag"),
        })
        {
            using var client = Client(service, user.Token);
            using var flagged = await client.PostAsJsonAsync(path, new { reason = "wrong" }, Cancel);
            Assert.Equal(HttpStatusCode.NoContent, flagged.StatusCode);
        }

        var summary = services.QueryContent(db => db.TopicSummaries.IgnoreQueryFilters().Single(item => item.TopicId == topic).Id);
        await services.QuestionReportsAsync(reports => reports.ReleaseAsync(question, Cancel));
        await services.CardReportsAsync(reports => reports.ReleaseAsync(card, Cancel));
        Assert.True(await services.SummaryReportsAsync(reports => reports.ReleaseAsync(summary, Cancel)));
    }

    // A topic outline with one learning text, and the short test over all topics
    private async Task FinishGoalAsync(User user, Guid goal)
    {
        using var content = Client(services.Content.CreateClient(), user.Token);
        using var requested = await content.PostAsJsonAsync("/outlines", new { learningGoalId = goal, subject = "Biologie", weeks = 2 }, Cancel);
        Assert.True(requested.IsSuccessStatusCode, $"The outline was answered with {requested.StatusCode}.");
        var outline = (await requested.Content.ReadFromJsonAsync<JsonElement>(Cancel)).GetProperty("id").GetGuid();
        await steps.WriteOutlinesAsync(Cancel);
        using var confirmed = await content.PutAsJsonAsync(
            $"/outlines/{outline}/confirmation", new { topics = new[] { new { name = "Die Zelle", subtopics = Array.Empty<string>() } } }, Cancel);
        Assert.Equal(HttpStatusCode.OK, confirmed.StatusCode);
        var lesson = (await confirmed.Content.ReadFromJsonAsync<JsonElement>(Cancel)).GetProperty("topics")[0].GetProperty("lesson").GetProperty("documentId").GetGuid();
        await steps.WriteLessonAsync(lesson, Cancel);

        using var assessment = Client(services.Assessment.CreateClient(), user.Token);
        await WaitForAsync(
            async () =>
            {
                using var opened = await assessment.PostAsJsonAsync("/quizzes/placement", new { learningGoalId = goal }, Cancel);
                return opened.StatusCode == HttpStatusCode.OK;
            },
            "The short test never got available.");
    }

    private async Task CreateDemoAsync(User user, Guid goal)
    {
        using var content = Client(services.Content.CreateClient(), user.Token);
        await SendAsync(content, "/demo", new { learningGoalId = goal }, HttpStatusCode.Created, Cancel);
    }

    private List<Guid> CardsOf(Guid topic) =>
        services.QueryFlashcards(db => db.Cards.IgnoreQueryFilters().Where(card => card.TopicId == topic).OrderBy(card => card.Id).Select(card => card.Id).ToList());

    private List<OwnedRow> RowsOf(User user) => OwnedData.RowsOf(services, user.Id);

    // Everything is sent and two reads a second apart find the same rows
    private async Task QuietAsync(params User[] users)
    {
        List<string> Read() => [.. users.SelectMany(RowsOf).Select(row => $"{row.Service} {row.Text}").Order(StringComparer.Ordinal)];
        var before = Read();
        await WaitForAsync(
            async () =>
            {
                await Task.Delay(TimeSpan.FromSeconds(1), Cancel);
                var now = Read();
                var quiet = now.SequenceEqual(before)
                    && users.All(user => OwnedData.InEach(services, db =>
                        db.Set<OutboxMessage>().Any(message => message.SentAt == null && message.Payload.Contains(user.Id))).Values.All(waiting => !waiting));
                before = now;
                return quiet;
            },
            "The rows of the users kept changing.");
    }

    private static string Listed(string what, IEnumerable<string> lines) => $"{what}:{Environment.NewLine}{string.Join(Environment.NewLine, lines)}";

    private sealed record User(HttpClient Browser, string Id, string Token, Guid Goal) : IDisposable
    {
        public void Dispose() => Browser.Dispose();
    }
}