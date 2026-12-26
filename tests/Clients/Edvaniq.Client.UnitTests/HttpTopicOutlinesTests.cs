using System.Net;
using System.Text;
using System.Text.Json;

using Edvaniq.Client.Core;

namespace Edvaniq.Client.UnitTests;

// #562: the topic outline through the web host, its paths, answers and problems.
public sealed class HttpTopicOutlinesTests
{
    private const string TraceId = "4bf92f3577b34da6a3ce929d0e0e4736";
    private const string Id = "5f0c4a3e-1b2d-4c5e-8f9a-0b1c2d3e4f50";
    private const string Goal = "1a2b3c4d-5e6f-4a7b-8c9d-0e1f2a3b4c5d";
    private const string Document = "0b6f7a1e-6a5d-4a8e-9a11-2b9f1c3d4e01";

    private static readonly OutlineRequest Biology = new(Guid.Parse(Goal), "Biologie", "Abitur", 6);

    private static string Outline(string status, string topics = "[]", string more = "") =>
        $$"""{"id":"{{Id}}","learningGoalId":"{{Goal}}","subject":"Biologie","goal":"Abitur","weeks":6,"status":"{{status}}","topics":{{topics}}{{more}}}""";

    [Fact]
    public async Task Request_PostsTheInput()
    {
        var sent = new List<(HttpMethod, string, string?)>();

        var outcome = await Outlines(sent, Answer(HttpStatusCode.Accepted, Outline("pending"))).RequestAsync(Biology, TestContext.Current.CancellationToken);

        var (method, path, body) = Assert.Single(sent);
        Assert.Equal((HttpMethod.Post, "/api/content/outlines"), (method, path));
        using var json = JsonDocument.Parse(body!);
        Assert.Equal(
            (Goal, "Biologie", "Abitur", 6),
            (json.RootElement.GetProperty("learningGoalId").GetString(), json.RootElement.GetProperty("subject").GetString(),
                json.RootElement.GetProperty("goal").GetString(), json.RootElement.GetProperty("weeks").GetInt32()));
        Assert.Equal((OutlineStatus.Pending, false), (outcome.Value!.Status, outcome.Value.Confirmed));
    }

    [Fact]
    public async Task Latest_AsksForTheGoal_AndReadsTheTopics()
    {
        var sent = new List<(HttpMethod, string, string?)>();
        var answer = Answer(HttpStatusCode.OK, Outline("ready", """[{"name":"Zelle","subtopics":["Kern","Membran"]},{"name":"Genetik"}]"""));

        var outcome = await Outlines(sent, answer).LatestAsync(Guid.Parse(Goal), TestContext.Current.CancellationToken);

        Assert.Equal((HttpMethod.Get, $"/api/content/outlines?learningGoalId={Goal}", null), Assert.Single(sent));
        Assert.Equal(["Zelle: Kern, Membran", "Genetik"], FakeTopicOutlines.Lines(outcome.Value!.Topics));
        Assert.All(outcome.Value.Topics, topic => Assert.Null(topic.Lesson));
    }

    [Theory]
    [InlineData("waiting", "turn", LessonStatus.Waiting)]
    [InlineData("waiting", "quota", LessonStatus.WaitingForQuota)]
    [InlineData("waiting", "ai", LessonStatus.WaitingForAi)]
    [InlineData("writing", null, LessonStatus.Writing)]
    [InlineData("questions", null, LessonStatus.Questions)]
    [InlineData("ready", null, LessonStatus.Ready)]
    [InlineData("failed", null, LessonStatus.Failed)]
    [InlineData("resting", null, LessonStatus.Waiting)]
    public async Task Lesson_IsRead(string status, string? waitsFor, LessonStatus expected)
    {
        var topics = $$"""
            [{"name":"Zelle","subtopics":[],"generations":3,
              "lesson":{"documentId":"{{Document}}","status":"{{status}}","waitsFor":{{JsonSerializer.Serialize(waitsFor)}},"startsAt":null,"failureCode":null,"failureReason":" "} }]
            """;

        var outcome = await Outlines([], Answer(HttpStatusCode.OK, Outline("ready", topics, ",\"confirmedAt\":\"2026-12-23T09:00:00Z\"")))
            .LatestAsync(Guid.Parse(Goal), TestContext.Current.CancellationToken);

        Assert.True(outcome.Value!.Confirmed);
        Assert.Equal(new OutlineLesson(expected, Guid.Parse(Document)), outcome.Value.Topics[0].Lesson);
    }

    [Theory]
    [InlineData("Inappropriate", true)]
    [InlineData("AiUnavailable", false)]
    public async Task Failed_CarriesItsReason(string code, bool inappropriate)
    {
        var body = Outline("failed", more: $",\"failureCode\":\"{code}\",\"failureReason\":\"Das ging nicht.\"");

        var outcome = await Outlines([], Answer(HttpStatusCode.OK, body)).LatestAsync(Guid.Parse(Goal), TestContext.Current.CancellationToken);

        Assert.Equal(
            (OutlineStatus.Failed, "Das ging nicht.", inappropriate),
            (outcome.Value!.Status, outcome.Value.FailureReason, outcome.Value.Inappropriate));
    }

    [Fact]
    public async Task RefusedInput_NamesTheField()
    {
        var outcome = await Outlines([], Problem(HttpStatusCode.BadRequest, """{"status":400,"errors":{"Subject":["Gib ein anderes Fach an."],"other":["x"]}}"""))
            .RequestAsync(Biology, TestContext.Current.CancellationToken);

        Assert.Equal(CallResult.Rejected, outcome.Result);
        Assert.Equal([new(OutlineValues.Fields.Subject, "Gib ein anderes Fach an.")], outcome.FieldErrors!);
    }

    // Names and order only, in one call.
    [Fact]
    public async Task Unclear_BringsItsAreas()
    {
        var body = Outline("unclear", more: ",\"direct\":true,\"areas\":[\"Java (Insel)\",\"Java (Sprache)\"]");

        var outcome = await Outlines([], Answer(HttpStatusCode.OK, body)).LatestAsync(Guid.Parse(Goal), TestContext.Current.CancellationToken);

        Assert.Equal((OutlineStatus.Unclear, true), (outcome.Value!.Status, outcome.Value.Direct));
        Assert.Equal(["Java (Insel)", "Java (Sprache)"], outcome.Value.Areas!);
    }

    [Fact]
    public async Task Confirm_PutsTheWholeOutline()
    {
        var sent = new List<(HttpMethod, string, string?)>();
        var answer = Answer(HttpStatusCode.OK, Outline("ready", """[{"name":"C#","subtopics":["LINQ"]}]""", ",\"confirmedAt\":\"2026-12-23T09:00:00Z\""));

        var outcome = await Outlines(sent, answer).ConfirmAsync(
            Guid.Parse(Id), [new("C#", ["LINQ"], new OutlineLesson(LessonStatus.Ready)), new("C++", [])], TestContext.Current.CancellationToken);

        var (method, path, body) = Assert.Single(sent);
        Assert.Equal((HttpMethod.Put, $"/api/content/outlines/{Id}/confirmation"), (method, path));
        using var json = JsonDocument.Parse(body!);
        Assert.Equal(
            """{"topics":[{"name":"C#","subtopics":["LINQ"]},{"name":"C++","subtopics":[]}]}""",
            JsonSerializer.Serialize(json.RootElement, new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
        Assert.True(outcome.Value!.Outline!.Confirmed);
    }

    [Fact]
    public async Task RefusedNames_SayWhichTopic()
    {
        var outcome = await ConfirmAsync(Problem(
            HttpStatusCode.BadRequest,
            """{"status":400,"errors":{"topics[3].name":["Doppelt."],"topics[0].subtopics[1]":["Zu lang."],"topics":["Zu viele."],"topics[x].name":["?"]}}"""));

        Assert.Equal(CallResult.Rejected, outcome.Result);
        Assert.Equal([new OutlineNameError(3, null, "Doppelt."), new OutlineNameError(0, 1, "Zu lang.")], outcome.Value!.NameErrors!);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, "tooManyTopics", CallResult.Rejected, OutlineRefusal.TooManyTopics)]
    [InlineData(HttpStatusCode.BadRequest, "tooManySubtopics", CallResult.Rejected, OutlineRefusal.TooManySubtopics)]
    [InlineData(HttpStatusCode.Conflict, "notReady", CallResult.Conflict, OutlineRefusal.NotReady)]
    [InlineData(HttpStatusCode.Conflict, "alreadyConfirmed", CallResult.Conflict, OutlineRefusal.AlreadyConfirmed)]
    [InlineData(HttpStatusCode.Conflict, "goalHasLessons", CallResult.Conflict, OutlineRefusal.GoalHasLessons)]
    public async Task Refusal_IsReadFromTheCode(HttpStatusCode status, string code, CallResult result, OutlineRefusal refusal)
    {
        var outcome = await ConfirmAsync(Problem(status, $$"""{"status":{{(int)status}},"code":"{{code}}"}"""));

        Assert.Equal((result, refusal), (outcome.Result, outcome.Value!.Refusal));
    }

    [Theory]
    [InlineData(HttpStatusCode.Conflict)]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task RefusalWithoutAKnownReason_FailsWithTheTrace(HttpStatusCode status)
    {
        var outcome = await ConfirmAsync(Problem(status, $$"""{"status":{{(int)status}},"code":"new","traceId":"{{TraceId}}"}"""));

        Assert.Equal((CallResult.Failed, TraceId), (outcome.Result, outcome.TraceId));
    }

    // The monthly budget and a paused AI hold it up for now, with Content's sentence.
    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task LimitOrPause_IsLimited_WithContentsSentence(HttpStatusCode status)
    {
        var body = $$"""{"status":{{(int)status}},"title":"Gerade pausiert."}""";

        var requested = await Outlines([], Problem(status, body)).RequestAsync(Biology, TestContext.Current.CancellationToken);
        var confirmed = await ConfirmAsync(Problem(status, body));

        Assert.Equal((CallResult.Limited, "Gerade pausiert."), (requested.Result, Assert.Single(requested.Messages!)));
        Assert.Equal((CallResult.Limited, "Gerade pausiert."), (confirmed.Result, Assert.Single(confirmed.Messages!)));
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, CallResult.SignedOut)]
    [InlineData(HttpStatusCode.NotFound, CallResult.NotFound)]
    [InlineData(HttpStatusCode.ServiceUnavailable, CallResult.Failed)]
    public async Task OtherProblems(HttpStatusCode status, CallResult expected) =>
        Assert.Equal(expected, (await Outlines([], Problem(status, "{}")).LatestAsync(Guid.Parse(Goal), TestContext.Current.CancellationToken)).Result);

    // No id, an unknown status or ready without topics: nothing to show.
    [Theory]
    [InlineData("""{"status":"pending"}""")]
    [InlineData("null")]
    [InlineData("<html>Bad Gateway</html>")]
    public async Task AnswerThatIsNoOutline_Fails(string body)
    {
        foreach (var answer in new[] { body, Outline("cooking"), Outline("ready"), Outline("unclear"), Outline("unclear", more: ",\"areas\":[]") })
        {
            var outcome = await Outlines([], Answer(HttpStatusCode.OK, answer)).LatestAsync(Guid.Parse(Goal), TestContext.Current.CancellationToken);
            Assert.Equal(CallResult.Failed, outcome.Result);
        }
    }

    private static Task<CallOutcome<OutlineConfirmation>> ConfirmAsync(HttpResponseMessage answer) =>
        Outlines([], answer).ConfirmAsync(Guid.Parse(Id), [new("Zelle", [])], TestContext.Current.CancellationToken);

    private static HttpTopicOutlines Outlines(List<(HttpMethod, string, string?)> sent, HttpResponseMessage answer) =>
        new(new HttpClient(new Handler(sent, answer)) { BaseAddress = new Uri("https://edvaniq.test/") });

    private static HttpResponseMessage Answer(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static HttpResponseMessage Problem(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/problem+json") };

    private sealed class Handler(List<(HttpMethod, string, string?)> sent, HttpResponseMessage answer) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            sent.Add((request.Method, request.RequestUri!.PathAndQuery, body));
            return answer;
        }
    }
}