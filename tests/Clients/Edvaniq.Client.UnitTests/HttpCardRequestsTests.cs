using System.Net;
using System.Text;

using Edvaniq.Client.Core;

namespace Edvaniq.Client.UnitTests;

public sealed class HttpCardRequestsTests
{
    private const string TraceId = "4bf92f3577b34da6a3ce929d0e0e4736";
    private const string TopicId = "5f0c4a3e-1b2d-4c5e-8f9a-0b1c2d3e4f50";

    private static readonly DateTime RequestedAt = new(2026, 12, 26, 9, 0, 0, DateTimeKind.Utc);

    private readonly List<(HttpMethod Method, Uri? Uri)> requests = [];

    [Fact]
    public async Task Request_Posts_AndReadsTheRunningRound()
    {
        var outcome = await Answering(HttpStatusCode.Accepted, State("pending")).RequestAsync(Guid.Parse(TopicId), TestContext.Current.CancellationToken);

        Assert.Equal([(HttpMethod.Post, new Uri($"https://edvaniq.test/api/content/topics/{TopicId}/cards"))], requests);
        Assert.Equal(new CardBatch(CardBatchStatus.Pending, 0, null, RequestedAt), outcome.Value);
    }

    [Theory]
    [InlineData("ready", "5", null, CardBatchStatus.Ready, 5, null)]
    [InlineData("ready", "0", null, CardBatchStatus.Ready, 0, null)]
    [InlineData("failed", "null", "Versuch es noch einmal.", CardBatchStatus.Failed, 0, "Versuch es noch einmal.")]
    [InlineData("failed", "null", "  ", CardBatchStatus.Failed, 0, null)]
    public async Task Get_ReadsHowItWent(string status, string cards, string? reason, CardBatchStatus expected, int count, string? sentence)
    {
        var outcome = await Answering(HttpStatusCode.OK, State(status, cards, reason)).GetAsync(Guid.Parse(TopicId), TestContext.Current.CancellationToken);

        Assert.Equal(HttpMethod.Get, Assert.Single(requests).Method);
        Assert.Equal(new CardBatch(expected, count, sentence, RequestedAt), outcome.Value);
    }

    [Theory]
    [InlineData(HttpStatusCode.Conflict, CallResult.NotReady)]
    [InlineData(HttpStatusCode.TooManyRequests, CallResult.Limited)]
    [InlineData(HttpStatusCode.ServiceUnavailable, CallResult.Limited)]
    public async Task Refusal_KeepsTheSentenceOfContent(HttpStatusCode status, CallResult result)
    {
        var outcome = await Answering(status, """{"title":"Ein Satz von Content."}""", "application/problem+json")
            .RequestAsync(Guid.Parse(TopicId), TestContext.Current.CancellationToken);

        Assert.Equal((result, "Ein Satz von Content."), (outcome.Result, Assert.Single(outcome.Messages!)));
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, CallResult.SignedOut)]
    [InlineData(HttpStatusCode.NotFound, CallResult.NotFound)]
    [InlineData(HttpStatusCode.Conflict, CallResult.Failed)]
    [InlineData(HttpStatusCode.ServiceUnavailable, CallResult.Failed)]
    [InlineData(HttpStatusCode.BadGateway, CallResult.Failed)]
    public async Task ProblemWithoutASentence(HttpStatusCode status, CallResult result)
    {
        var outcome = await Answering(status, $$"""{"traceId":"{{TraceId}}"}""", "application/problem+json")
            .RequestAsync(Guid.Parse(TopicId), TestContext.Current.CancellationToken);

        Assert.Equal(result, outcome.Result);
        Assert.Equal(status == HttpStatusCode.BadGateway ? TraceId : null, outcome.TraceId);
    }

    [Theory]
    [InlineData("""{"requestedAt":"2026-12-26T09:00:00Z"}""")]
    [InlineData("""{"status":"cooking","requestedAt":"2026-12-26T09:00:00Z"}""")]
    [InlineData("""{"status":"ready","newCards":5}""")]
    [InlineData("<html>Bad Gateway</html>")]
    [InlineData("null")]
    public async Task AnswerThatIsNoRound_Fails(string body)
    {
        var outcome = await Answering(HttpStatusCode.OK, body).GetAsync(Guid.Parse(TopicId), TestContext.Current.CancellationToken);

        Assert.Equal(CallResult.Failed, outcome.Result);
    }

    private static string State(string status, string cards = "null", string? reason = null) =>
        $$"""
        {"topicId":"{{TopicId}}","status":"{{status}}","newCards":{{cards}},"failureCode":null,
         "failureReason":{{System.Text.Json.JsonSerializer.Serialize(reason)}},"requestedAt":"2026-12-26T09:00:00Z","readyAt":null}
        """;

    private HttpCardRequests Answering(HttpStatusCode status, string body, string type = "application/json") =>
        new(new HttpClient(new Handler(request =>
        {
            requests.Add((request.Method, request.RequestUri));
            return new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, type) };
        }))
        {
            BaseAddress = new Uri("https://edvaniq.test/"),
        });

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(answer(request));
    }
}