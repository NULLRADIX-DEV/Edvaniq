using System.Net;
using System.Text;

using Edvaniq.Client.Core;

namespace Edvaniq.Client.UnitTests;

// #557: the demo learning goal through the web host
public sealed class HttpDemoTests
{
    private const string TraceId = "4bf92f3577b34da6a3ce929d0e0e4736";

    private static readonly Guid Goal = Guid.Parse("1a2b3c4d-5e6f-4a7b-8c9d-0e1f2a3b4c5d");

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("""[{"id":"0b6f7a1e-6a5d-4a8e-9a11-2b9f1c3d4e01","title":"Suchen in Listen"}]""", true)]
    [InlineData("[]", false)]
    public async Task Find_ReadsTheGoal_AndWhetherThereIsMaterial(string documents, bool hasMaterial)
    {
        var handler = new Handler(HttpStatusCode.OK, Demo(documents));

        var outcome = await handler.Demo.FindAsync(Cancel);

        Assert.Equal(new DemoInfo(Goal, hasMaterial), outcome.Value);
        Assert.Equal(("GET /api/content/demo", null), Assert.Single(handler.Sent));
    }

    [Theory]
    [InlineData(HttpStatusCode.Created)]
    [InlineData(HttpStatusCode.OK)]
    public async Task Create_SendsTheGoal(HttpStatusCode status)
    {
        var handler = new Handler(status, Demo("[{}]"));

        var outcome = await handler.Demo.CreateAsync(Goal, Cancel);

        Assert.Equal(new DemoInfo(Goal, true), outcome.Value);
        Assert.Equal(("POST /api/content/demo", $$"""{"learningGoalId":"{{Goal}}"}"""), Assert.Single(handler.Sent));
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, CallResult.SignedOut, null)]
    [InlineData(HttpStatusCode.NotFound, CallResult.NotFound, null)]
    [InlineData(HttpStatusCode.BadRequest, CallResult.Failed, TraceId)]
    [InlineData(HttpStatusCode.InternalServerError, CallResult.Failed, TraceId)]
    [InlineData(HttpStatusCode.ServiceUnavailable, CallResult.Failed, null)]
    public async Task EachProblem_HasItsResult(HttpStatusCode status, CallResult expected, string? trace)
    {
        var body = $$"""{"status":{{(int)status}},"traceId":"{{TraceId}}"}""";

        Assert.Equal(expected, (await new Handler(status, body, "application/problem+json").Demo.FindAsync(Cancel)).Result);
        var created = await new Handler(status, body, "application/problem+json").Demo.CreateAsync(Goal, Cancel);

        Assert.Equal((expected, trace), (created.Result, created.TraceId));
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task LimitOrPlanningDown_BringsItsSentence(HttpStatusCode status)
    {
        var body = $$"""{"status":{{(int)status}},"title":"Versuch es gleich noch einmal."}""";

        var outcome = await new Handler(status, body, "application/problem+json").Demo.CreateAsync(Goal, Cancel);

        Assert.Equal((CallResult.Limited, "Versuch es gleich noch einmal."), (outcome.Result, Assert.Single(outcome.Messages!)));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("<html>Bad Gateway</html>")]
    public async Task AnswerThatIsNoDemo_Fails(string body) =>
        Assert.Equal(CallResult.Failed, (await new Handler(HttpStatusCode.OK, body).Demo.FindAsync(Cancel)).Result);

    private static string Demo(string documents) =>
        $$$"""{"learningGoalId":"{{{Goal}}}","documents":{{{documents}}},"material":{"author":"Edvaniq-Team","license":"CC0-1.0"}}""";

    private sealed class Handler(HttpStatusCode status, string answer, string type = "application/json") : HttpMessageHandler
    {
        public List<(string Call, string? Body)> Sent { get; } = [];

        public HttpDemo Demo => new(new HttpClient(this) { BaseAddress = new Uri("https://edvaniq.test/") });

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Sent.Add((
                $"{request.Method} {request.RequestUri!.PathAndQuery}",
                request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken)));
            return new HttpResponseMessage(status) { Content = new StringContent(answer, Encoding.UTF8, type) };
        }
    }
}