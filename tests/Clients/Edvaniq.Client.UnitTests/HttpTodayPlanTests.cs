using System.Net;
using System.Text;

using Edvaniq.Client.Core;

namespace Edvaniq.Client.UnitTests;

// Today's plan through the web host: the path, how Planning's answer is read, and how errors come back.
public sealed class HttpTodayPlanTests
{
    private const string TraceId = "4bf92f3577b34da6a3ce929d0e0e4736";
    private const string Learn = "5f0c4a3e-1b2d-4c5e-8f9a-0b1c2d3e4f50";
    private const string Review = "6a1b2c3d-4e5f-4a6b-8c7d-9e0f1a2b3c4d";
    private const string Shortened = "7b2c3d4e-5f6a-4b7c-9d8e-0f1a2b3c4d5e";
    private const string NotReady = "0b6f7a1e-6a5d-4a8e-9a11-2b9f1c3d4e01";
    private const string Goal = "2b3c4d5e-6f7a-4b8c-9d0e-1f2a3b4c5d6e";
    private const string OtherGoal = "2b3c4d5e-6f7a-4b8c-9d0e-1f2a3b4c5d6f";

    [Fact]
    public async Task Get_ReadsBlocksAndHints()
    {
        var requests = new List<HttpRequestMessage>();
        var plans = Plans(requests, Answer(HttpStatusCode.OK, $$"""
            {"studyDay":"2026-11-11",
             "blocks":[{"topicId":"{{Review}}","minutes":10,"kind":"review","learningGoalId":"{{Goal}}"},
             {"topicId":"{{Learn}}","minutes":20,"kind":"learn","learningGoalId":"{{OtherGoal}}"}],
             "emptyReason":null,"masteryAvailable":false,"shortenedTopicIds":["{{Shortened}}"],"questionPoolsAvailable":true,
             "notReadyTopicIds":["{{NotReady}}"],"examDate":"2027-03-01","daysToExam":110,
             "learningGoals":[{"id":"{{Goal}}","name":"Bio-Klausur","examDate":"2027-03-01","daysToExam":110},
             {"id":"{{OtherGoal}}","name":"C# lernen","examDate":null,"daysToExam":null}]}
            """));

        var outcome = await plans.GetAsync(TestContext.Current.CancellationToken);

        var request = Assert.Single(requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal(new Uri("https://edvaniq.test/api/planning/plan/today"), request.RequestUri);
        Assert.Equal(CallResult.Ok, outcome.Result);
        var plan = outcome.Value!;
        Assert.Equal(new DateOnly(2026, 11, 11), plan.StudyDay);
        Assert.Equal(
            [
                new PlanBlock(Guid.Parse(Review), 10, BlockKind.Review, LearningGoalId: Guid.Parse(Goal)),
                new PlanBlock(Guid.Parse(Learn), 20, BlockKind.Learn, LearningGoalId: Guid.Parse(OtherGoal)),
            ],
            plan.Blocks);
        Assert.Null(plan.Empty);
        Assert.False(plan.MasteryAvailable);
        Assert.Equal([Guid.Parse(Shortened)], plan.ShortenedTopicIds);
        Assert.Equal([Guid.Parse(NotReady)], plan.NotReadyTopicIds);
        Assert.Equal(
            [new PlanGoal(Guid.Parse(Goal), "Bio-Klausur", new DateOnly(2027, 3, 1), 110), new PlanGoal(Guid.Parse(OtherGoal), "C# lernen")],
            plan.Goals);
    }

    // #515: an older Planning says nothing about it, and a new cause is no hint
    [Theory]
    [InlineData("", null, null)]
    [InlineData(",\"minutesToday\":0,\"overbooked\":null", 0, null)]
    [InlineData(",\"minutesToday\":20,\"overbooked\":{\"cause\":\"budget\",\"topicIds\":[]}", 20, OverbookingCause.Budget)]
    [InlineData(",\"minutesToday\":20,\"overbooked\":{\"cause\":\"examTooClose\",\"topicIds\":[]}", 20, OverbookingCause.ExamTooClose)]
    [InlineData(",\"minutesToday\":20,\"overbooked\":{\"cause\":\"somethingNew\",\"topicIds\":[]}", 20, null)]
    public async Task Get_ReadsShareAndOverbooking(string fields, int? minutes, OverbookingCause? cause)
    {
        var plans = Plans([], Answer(HttpStatusCode.OK, $$"""
            {"studyDay":"2026-11-11","blocks":[],"masteryAvailable":true,"learningGoals":[{"id":"{{Goal}}","name":"Bio-Klausur"{{fields}}}]}
            """));

        var goal = Assert.Single((await plans.GetAsync(TestContext.Current.CancellationToken)).Value!.Goals);

        Assert.Equal((minutes, cause), (goal.MinutesToday, goal.Overbooked?.Cause));
    }

    // #466: a plan that doesn't say it has its cards
    [Theory]
    [InlineData("", true)]
    [InlineData(",\"dueCards\":3,\"cardsAvailable\":true", true)]
    [InlineData(",\"dueCards\":null,\"cardsAvailable\":false", false)]
    public async Task Get_ReadsWhetherTheCardsAnswered(string fields, bool expected)
    {
        var plans = Plans([], Answer(HttpStatusCode.OK, $$"""{"studyDay":"2026-11-11","blocks":[],"masteryAvailable":true{{fields}}}"""));

        var outcome = await plans.GetAsync(TestContext.Current.CancellationToken);

        Assert.Equal(expected, outcome.Value!.CardsAvailable);
    }

    [Theory]
    [InlineData("noTopics", PlanEmpty.NoTopics)]
    [InlineData("questionsPending", PlanEmpty.QuestionsPending)]
    [InlineData("allMastered", PlanEmpty.AllMastered)]
    [InlineData("examToday", PlanEmpty.ExamToday)]
    [InlineData("examOver", PlanEmpty.ExamOver)]
    [InlineData("somethingNew", null)]
    [InlineData(null, null)]
    public async Task Get_ReadsTheEmptyReason(string? reason, PlanEmpty? expected)
    {
        var json = reason is null ? "null" : $"\"{reason}\"";
        var plans = Plans([], Answer(HttpStatusCode.OK, $$"""
            {"studyDay":"2026-11-11","blocks":[],"emptyReason":{{json}},"masteryAvailable":true,"shortenedTopicIds":[],
             "questionPoolsAvailable":true,"notReadyTopicIds":[]}
            """));

        var outcome = await plans.GetAsync(TestContext.Current.CancellationToken);

        Assert.Equal(CallResult.Ok, outcome.Result);
        Assert.Equal(expected, outcome.Value!.Empty);
        Assert.Empty(outcome.Value.Blocks);
    }

    // #383: which blocks are done and the state of today's goal, an unknown state counts as none.
    [Theory]
    [InlineData("\"reached\"", DailyGoal.Reached)]
    [InlineData("\"open\"", DailyGoal.Open)]
    [InlineData("\"none\"", DailyGoal.None)]
    [InlineData("\"somethingNew\"", DailyGoal.None)]
    [InlineData("null", DailyGoal.None)]
    public async Task Get_ReadsDoneBlocksAndTheDailyGoal(string goal, DailyGoal expected)
    {
        var plans = Plans([], Answer(HttpStatusCode.OK, $$"""
            {"studyDay":"2026-11-11","blocks":[{"topicId":"{{Review}}","minutes":10,"kind":"review","id":"{{NotReady}}","done":true},
             {"topicId":"{{Learn}}","minutes":20,"kind":"learn","id":"{{Shortened}}","done":false}],
             "masteryAvailable":true,"dailyGoal":{{goal}}}
            """));

        var outcome = await plans.GetAsync(TestContext.Current.CancellationToken);

        Assert.Equal(CallResult.Ok, outcome.Result);
        Assert.Equal([true, false], outcome.Value!.Blocks.Select(block => block.Done));
        Assert.Equal(expected, outcome.Value.DailyGoal);
    }

    // #409: the block Jetzt lernen goes on with, only when it is one of the plan's blocks
    [Theory]
    [InlineData(Shortened, Shortened)]
    [InlineData("0f0f0f0f-0f0f-4f0f-8f0f-0f0f0f0f0f0f", null)]
    [InlineData(null, null)]
    public async Task Get_ReadsTheNextBlock(string? next, string? expected)
    {
        var plans = Plans([], Answer(HttpStatusCode.OK, $$"""
            {"studyDay":"2026-11-11","blocks":[{"topicId":"{{Review}}","minutes":10,"kind":"review","id":"{{NotReady}}","done":true},
             {"topicId":"{{Learn}}","minutes":20,"kind":"learn","id":"{{Shortened}}","done":false}],
             "masteryAvailable":true,"dailyGoal":"open","nextBlockId":{{(next is null ? "null" : $"\"{next}\"")}}}
            """));

        var outcome = await plans.GetAsync(TestContext.Current.CancellationToken);

        Assert.Equal(expected is null ? null : Guid.Parse(expected), outcome.Value!.NextBlockId);
    }

    // #396: a session starts with the block's id, older hosts send none
    [Fact]
    public async Task Get_ReadsTheBlockIds()
    {
        var plans = Plans([], Answer(HttpStatusCode.OK, $$"""
            {"studyDay":"2026-11-11","blocks":[{"topicId":"{{Review}}","minutes":10,"kind":"review","id":"{{NotReady}}"},
             {"topicId":"{{Learn}}","minutes":20,"kind":"learn"}],"masteryAvailable":true}
            """));

        var outcome = await plans.GetAsync(TestContext.Current.CancellationToken);

        Assert.Equal<Guid?>([Guid.Parse(NotReady), null], outcome.Value!.Blocks.Select(block => block.Id));
    }

    // #529: a reason nobody here knows, or an exam without its days, is none
    [Theory]
    [InlineData("""{"kind":"due","daysToExam":null}""", BlockReasonKind.Due, null)]
    [InlineData("""{"kind":"weakness","daysToExam":null}""", BlockReasonKind.Weakness, null)]
    [InlineData("""{"kind":"new"}""", BlockReasonKind.New, null)]
    [InlineData("""{"kind":"continue","daysToExam":null}""", BlockReasonKind.Continue, null)]
    [InlineData("""{"kind":"exam","daysToExam":3}""", BlockReasonKind.Exam, 3)]
    [InlineData("""{"kind":"exam","daysToExam":null}""", null, null)]
    [InlineData("""{"kind":"exam","daysToExam":0}""", null, null)]
    [InlineData("""{"kind":"somethingNew","daysToExam":3}""", null, null)]
    [InlineData("{}", null, null)]
    [InlineData("null", null, null)]
    public async Task Get_ReadsTheReason(string reason, BlockReasonKind? kind, int? days)
    {
        var plans = Plans([], Answer(HttpStatusCode.OK, $$"""
            {"studyDay":"2026-11-11","blocks":[{"topicId":"{{Learn}}","minutes":5,"kind":"learn","reason":{{reason}}}],"masteryAvailable":true}
            """));

        var outcome = await plans.GetAsync(TestContext.Current.CancellationToken);

        var block = Assert.Single(outcome.Value!.Blocks);
        Assert.Equal(kind is null ? null : new BlockReason(kind.Value, days), block.Reason);
        Assert.Equal(BlockKind.Learn, block.Kind);
    }

    // Planning may add kinds and fields later, the plan still comes through.
    [Fact]
    public async Task Get_UnknownKindAndMissingLists_StillGetThrough()
    {
        var plans = Plans([], Answer(HttpStatusCode.OK, $$"""
            {"studyDay":"2026-11-11","blocks":[{"topicId":"{{Learn}}","minutes":5,"kind":"exam","mood":"due"}],
             "masteryAvailable":true}
            """));

        var outcome = await plans.GetAsync(TestContext.Current.CancellationToken);

        Assert.Equal(CallResult.Ok, outcome.Result);
        Assert.Equal([new PlanBlock(Guid.Parse(Learn), 5, null)], outcome.Value!.Blocks);
        Assert.Empty(outcome.Value.ShortenedTopicIds);
        Assert.Empty(outcome.Value.NotReadyTopicIds);
        Assert.Empty(outcome.Value.Goals);
    }

    [Fact]
    public async Task Get_Unauthorized_IsSignedOut()
    {
        var outcome = await Plans([], Problem(HttpStatusCode.Unauthorized)).GetAsync(TestContext.Current.CancellationToken);

        Assert.Equal(CallResult.SignedOut, outcome.Result);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadGateway)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task Get_Error_FailsWithTheTrace(HttpStatusCode status)
    {
        var outcome = await Plans([], Problem(status)).GetAsync(TestContext.Current.CancellationToken);

        Assert.Equal(CallResult.Failed, outcome.Result);
        Assert.Equal(TraceId, outcome.TraceId);
    }

    [Theory]
    [InlineData("""{"studyDay":"2026-11-11"}""")]
    [InlineData("<html>Bad Gateway</html>")]
    [InlineData("null")]
    public async Task Get_AnswerThatIsNoPlan_Fails(string body)
    {
        var outcome = await Plans([], Answer(HttpStatusCode.OK, body)).GetAsync(TestContext.Current.CancellationToken);

        Assert.Equal(CallResult.Failed, outcome.Result);
    }

    [Fact]
    public async Task Get_NoConnection_Fails()
    {
        var plans = new HttpTodayPlan(Client((_, _) => throw new HttpRequestException("gone")));

        var outcome = await plans.GetAsync(TestContext.Current.CancellationToken);

        Assert.Equal(CallResult.Failed, outcome.Result);
    }

    private static HttpTodayPlan Plans(List<HttpRequestMessage> requests, HttpResponseMessage answer) =>
        new(Client((request, _) =>
        {
            requests.Add(request);
            return Task.FromResult(answer);
        }));

    private static HttpClient Client(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> answer) =>
        new(new Handler(answer)) { BaseAddress = new Uri("https://edvaniq.test/") };

    private static HttpResponseMessage Answer(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static HttpResponseMessage Problem(HttpStatusCode status) =>
        new(status)
        {
            Content = new StringContent($$"""{"status":{{(int)status}},"traceId":"{{TraceId}}"}""", Encoding.UTF8, "application/problem+json"),
        };

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> answer)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            answer(request, cancellationToken);
    }
}