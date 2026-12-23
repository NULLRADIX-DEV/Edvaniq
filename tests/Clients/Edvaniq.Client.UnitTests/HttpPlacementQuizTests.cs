using System.Net;
using System.Text;

using Edvaniq.Client.Core;

namespace Edvaniq.Client.UnitTests;

// #552: the short test through the web host, what goes out and how each answer comes back.
public sealed class HttpPlacementQuizTests
{
    private static readonly Guid Goal = Guid.Parse("7f0a3b52-6f0e-4f0e-9d3a-0c6f1b2d4e55");
    private static readonly Guid Id = Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e");
    private static readonly Guid Document = Guid.Parse("6f9619ff-8b86-d011-b42d-00cf4fc964ff");

    private readonly Host host = new();

    private HttpPlacementQuiz Quiz => new(new HttpClient(host) { BaseAddress = new Uri("https://edvaniq.test/") });

    [Theory]
    [InlineData("unavailable", PlacementStatus.Unavailable, false)]
    [InlineData("available", PlacementStatus.Available, true)]
    [InlineData("started", PlacementStatus.Started, true)]
    [InlineData("finished", PlacementStatus.Finished, false)]
    [InlineData("resting", PlacementStatus.Unavailable, false)]
    public async Task Status_IsRead(string status, PlacementStatus expected, bool offered)
    {
        host.Answer(HttpStatusCode.OK, $$"""{"learningGoalId":"{{Goal}}","status":"{{status}}","questions":[]}""");

        var outcome = await Quiz.FindAsync(Goal, TestContext.Current.CancellationToken);

        Assert.Equal((expected, offered), (outcome.Value!.Status, outcome.Value.IsOffered));
        Assert.Equal($"GET /api/assessment/quizzes/placement?learningGoalId={Goal} ", Assert.Single(host.Requests));
    }

    // Should a grade ever come too early, the page never gets it.
    [Theory]
    [InlineData("started", false)]
    [InlineData("finished", true)]
    public async Task Result_OnlyCountsAtTheEnd(string status, bool there)
    {
        host.Answer(HttpStatusCode.OK, Body(status, """{"correct":false,"chosen":[1],"answers":[0],"explanation":"Weil."}"""));

        var outcome = await Quiz.StartAsync(Goal, TestContext.Current.CancellationToken);

        var question = Assert.Single(outcome.Value!.Questions);
        Assert.Equal((Id, Document, true), (question.Id, question.DocumentId, question.Answered));
        Assert.Equal(there, question.Result is not null);
        Assert.Equal($$"""POST /api/assessment/quizzes/placement {"learningGoalId":"{{Goal}}"}""", Assert.Single(host.Requests));
    }

    [Fact]
    public async Task Finish_ReadsAnOpenQuestionToo()
    {
        host.Answer(HttpStatusCode.OK, Body("finished", """{"correct":null,"chosen":[],"answers":[0],"explanation":"Weil."}"""));

        var outcome = await Quiz.FinishAsync(Goal, TestContext.Current.CancellationToken);

        Assert.Null(outcome.Value!.Questions[0].Result!.Correct);
        Assert.StartsWith("POST /api/assessment/quizzes/placement/finish ", Assert.Single(host.Requests), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("singleChoice", new[] { 1 }, """{"responseTimeMs":1200,"option":1}""")]
    [InlineData("trueFalse", new[] { 0 }, """{"responseTimeMs":1200,"option":0}""")]
    [InlineData("multipleChoice", new[] { 2, 0 }, """{"responseTimeMs":1200,"options":[0,2]}""")]
    public async Task Answer_SendsOneKindOfChoice(string type, int[] chosen, string body)
    {
        host.Answer(HttpStatusCode.NoContent, "");

        var outcome = await Quiz.AnswerAsync(Question(type), chosen, 1200, TestContext.Current.CancellationToken);

        Assert.Equal(CallResult.Ok, outcome.Result);
        Assert.Equal($"POST /api/assessment/quizzes/placement/questions/{Id}/answer {body}", Assert.Single(host.Requests));
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, CallResult.SignedOut)]
    [InlineData(HttpStatusCode.NotFound, CallResult.NotFound)]
    [InlineData(HttpStatusCode.Conflict, CallResult.NotReady)]
    [InlineData(HttpStatusCode.TooManyRequests, CallResult.Limited)]
    [InlineData(HttpStatusCode.BadGateway, CallResult.Failed)]
    public async Task Refusals_AreToldApart(HttpStatusCode status, CallResult expected)
    {
        host.Answer(status, "{}");

        Assert.Equal(expected, (await Quiz.StartAsync(Goal, TestContext.Current.CancellationToken)).Result);
        Assert.Equal(expected, (await Quiz.FinishAsync(Goal, TestContext.Current.CancellationToken)).Result);
        Assert.Equal(expected, (await Quiz.AnswerAsync(Question("singleChoice"), [0], 1, TestContext.Current.CancellationToken)).Result);
    }

    [Theory]
    [InlineData("<html></html>")]
    [InlineData("{}")]
    [InlineData("""{"status":"started","questions":[{"id":"0f8fad5b-d9cb-469f-a165-70867728950e","questionId":"0f8fad5b-d9cb-469f-a165-70867728950e","text":"Was?","options":["nur eine"],"answered":false}]}""")]
    public async Task AnUnreadableAnswer_IsAFailure(string body)
    {
        host.Answer(HttpStatusCode.OK, body);

        Assert.Equal(CallResult.Failed, (await Quiz.FindAsync(Goal, TestContext.Current.CancellationToken)).Result);
    }

    [Fact]
    public async Task AResultPointingNowhere_IsAFailure()
    {
        host.Answer(HttpStatusCode.OK, Body("finished", """{"correct":true,"chosen":[7],"answers":[0],"explanation":"Weil."}"""));

        Assert.Equal(CallResult.Failed, (await Quiz.FindAsync(Goal, TestContext.Current.CancellationToken)).Result);
    }

    private static PlacementQuestion Question(string type) => new(Id, Guid.NewGuid(), type, "Was?", ["a", "b", "c"], false);

    private static string Body(string status, string result) =>
        $$"""{"learningGoalId":"{{Goal}}","status":"{{status}}","questions":[{"id":"{{Id}}","topicId":"{{Goal}}","questionId":"{{Id}}","documentId":"{{Document}}","type":"singleChoice","text":"Was?","options":["a","b"],"answered":true,"result":{{result}}}]}""";

    private sealed class Host : HttpMessageHandler
    {
        private (HttpStatusCode Status, string Body) answer;

        public List<string> Requests { get; } = [];

        public void Answer(HttpStatusCode status, string body) => answer = (status, body);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var sent = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add($"{request.Method} {request.RequestUri!.PathAndQuery} {sent}");
            return new HttpResponseMessage(answer.Status) { Content = new StringContent(answer.Body, Encoding.UTF8, "application/json") };
        }
    }
}