using System.Net;
using System.Text;

using Edvaniq.Client.Core;

namespace Edvaniq.Client.UnitTests;

// #475: how a report goes out and what comes back, the same for questions, summaries and cards
public sealed class HttpReportTests
{
    private const string TraceId = "4bf92f3577b34da6a3ce929d0e0e4736";
    private const string Limited = "Gerade sind es zu viele Anfragen.";

    private static readonly Guid Id = Guid.Parse("6a1b2c3d-4e5f-4a6b-8c7d-9e0f1a2b3c4d");

    [Theory]
    [InlineData(ReportReason.Wrong, "{\"reason\":\"wrong\"}")]
    [InlineData(ReportReason.Inappropriate, "{\"reason\":\"inappropriate\"}")]
    [InlineData(null, "{\"reason\":null}")]
    public async Task Report_NamesItsTargetAndReason(ReportReason? reason, string body)
    {
        var host = new Host(() => new HttpResponseMessage(HttpStatusCode.NoContent));
        using var http = new HttpClient(host) { BaseAddress = new Uri("https://host/") };

        var question = await new HttpQuiz(http).FlagAsync(Id, reason, TestContext.Current.CancellationToken);
        var summary = await new HttpTopicSummaries(http).FlagAsync(Id, SummaryLength.Short, reason, TestContext.Current.CancellationToken);
        var card = await new HttpCards(http).FlagAsync(Id, reason, TestContext.Current.CancellationToken);

        Assert.Equal((CallResult.Ok, CallResult.Ok, CallResult.Ok), (question.Result, summary.Result, card.Result));
        Assert.Equal(
            [
                ("POST", $"/api/assessment/questions/{Id:D}/flag", body),
                ("POST", $"/api/content/topics/{Id:D}/summaries/short/flag", body),
                ("POST", $"/api/flashcards/cards/{Id:D}/flag", body),
            ],
            host.Calls);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, CallResult.SignedOut)]
    [InlineData(HttpStatusCode.NotFound, CallResult.NotFound)]
    [InlineData(HttpStatusCode.TooManyRequests, CallResult.Limited)]
    [InlineData(HttpStatusCode.BadRequest, CallResult.Failed)]
    [InlineData(HttpStatusCode.InternalServerError, CallResult.Failed)]
    public async Task Refused_SaysHow(HttpStatusCode status, CallResult result)
    {
        using var http = new HttpClient(new Host(() => new HttpResponseMessage(status)
        {
            Content = new StringContent($$"""{"title":"{{Limited}}","traceId":"{{TraceId}}"}""", Encoding.UTF8, "application/problem+json"),
        }))
        { BaseAddress = new Uri("https://host/") };

        var outcome = await new HttpQuiz(http).FlagAsync(Id, null, TestContext.Current.CancellationToken);

        Assert.Equal(result, outcome.Result);
        Assert.Equal(result == CallResult.Failed ? TraceId : null, outcome.TraceId);
        Assert.Equal(result == CallResult.Limited ? [Limited] : null, outcome.Messages);
    }

    // All questions of the quiz are reported: it is there, just empty.
    [Fact]
    public async Task QuizWithoutQuestions_GetsThrough()
    {
        using var http = new HttpClient(new Host(() => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(
                $$"""{"id":"{{Id}}","blockId":"{{Id}}","topicId":"{{Id}}","questions":[],"poolTooSmall":false}""", Encoding.UTF8, "application/json"),
        }))
        { BaseAddress = new Uri("https://host/") };

        var outcome = await new HttpQuiz(http).OpenAsync(Id, Id, 10, TestContext.Current.CancellationToken);

        Assert.Equal(CallResult.Ok, outcome.Result);
        Assert.Empty(outcome.Value!.Questions);
    }

    private sealed class Host(Func<HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<(string Method, string Path, string Body)> Calls { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls.Add((request.Method.Method, request.RequestUri!.AbsolutePath, await request.Content!.ReadAsStringAsync(cancellationToken)));
            return answer();
        }
    }
}