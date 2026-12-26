using System.Net;
using System.Text;

using Edvaniq.Client.Core;

namespace Edvaniq.Client.UnitTests;

// #443: the cards for today and their ratings
public sealed class HttpCardReviewTests
{
    private const string TraceId = "4bf92f3577b34da6a3ce929d0e0e4736";

    private static readonly Guid Card = Guid.Parse("0b6f7a1e-6a5d-4a8e-9a11-2b9f1c3d4e01");
    private static readonly Guid Topic = Guid.Parse("3c1d2e4f-0a1b-4c5d-8e6f-7a8b9c0d1e2f");

    [Fact]
    public async Task Today_AsksForTopicAndLimit_OnlyWhenGiven()
    {
        var requests = new List<string>();
        const string Body = """{"cards":[],"remainingDue":3,"newCardLimitReached":true,"masteryAvailable":true}""";

        await CallAsync(cards => cards.ListTodayAsync(), HttpStatusCode.OK, Body, requests);
        await CallAsync(cards => cards.ListTodayAsync(Topic), HttpStatusCode.OK, Body, requests);
        var outcome = await CallAsync(cards => cards.ListTodayAsync(Topic, 20), HttpStatusCode.OK, Body, requests);

        Assert.Equal(
            [
                "GET /api/flashcards/cards/today ",
                $"GET /api/flashcards/cards/today?topicId={Topic} ",
                $"GET /api/flashcards/cards/today?topicId={Topic}&limit=20 ",
            ],
            requests);
        Assert.Equal((CallResult.Ok, 3, 0, true), (outcome.Result, outcome.Value!.RemainingDue, outcome.Value.Cards.Count, outcome.Value.NewCardLimitReached));
    }

    [Theory]
    [InlineData(CardRating.Again, "again")]
    [InlineData(CardRating.Hard, "hard")]
    [InlineData(CardRating.Good, "good")]
    [InlineData(CardRating.Easy, "easy")]
    public async Task Review_SendsAndReadsTheRating(CardRating rating, string name)
    {
        var requests = new List<string>();
        var body = $$"""{"id":"{{Guid.NewGuid()}}","cardId":"{{Card}}","number":2,"rating":"{{name}}","dueOn":"2026-12-24","nextReviewNumber":3}""";

        var outcome = await CallAsync(cards => cards.ReviewAsync(new CardReview(Card, 2, rating, 1500)), HttpStatusCode.OK, body, requests);

        Assert.Equal([$$"""POST /api/flashcards/cards/{{Card}}/reviews {"number":2,"rating":"{{name}}","responseTimeMs":1500,"sessionId":null}"""], requests);
        Assert.Equal(CallOutcome<ReviewedCard>.Ok(new ReviewedCard(rating, 3)), outcome);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, CallResult.SignedOut, null)]
    [InlineData(HttpStatusCode.NotFound, CallResult.NotFound, null)]
    [InlineData(HttpStatusCode.Conflict, CallResult.Rejected, null)]
    [InlineData(HttpStatusCode.BadRequest, CallResult.Failed, TraceId)]
    [InlineData(HttpStatusCode.BadGateway, CallResult.Failed, TraceId)]
    public async Task Review_OtherAnswers(HttpStatusCode status, CallResult result, string? traceId)
    {
        var outcome = await CallAsync(cards => cards.ReviewAsync(new CardReview(Card, 1, CardRating.Good, 0)), status, Problem(status));

        Assert.Equal((result, traceId), (outcome.Result, outcome.TraceId));
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, CallResult.SignedOut, null)]
    [InlineData(HttpStatusCode.ServiceUnavailable, CallResult.Failed, TraceId)]
    public async Task Today_OtherAnswers(HttpStatusCode status, CallResult result, string? traceId)
    {
        var outcome = await CallAsync(cards => cards.ListTodayAsync(), status, Problem(status));

        Assert.Equal((result, traceId), (outcome.Result, outcome.TraceId));
    }

    // Neither may look like an empty day or a stored rating
    [Theory]
    [InlineData("<html></html>")]
    [InlineData("{}")]
    [InlineData("""{"cards":null,"remainingDue":0}""")]
    [InlineData("""{"rating":"perfect","nextReviewNumber":2}""")]
    public async Task OkWithoutAReadableAnswer_Fails(string body)
    {
        Assert.Equal(CallResult.Failed, (await CallAsync(cards => cards.ListTodayAsync(), HttpStatusCode.OK, body)).Result);
        Assert.Equal(CallResult.Failed, (await CallAsync(cards => cards.ReviewAsync(new CardReview(Card, 1, CardRating.Good, 0)), HttpStatusCode.OK, body)).Result);
    }

    // #459: only what is left of the review's cards
    [Fact]
    public async Task ForReview_NamesLimitTopicsAndSessions()
    {
        var requests = new List<string>();
        Guid other = Guid.NewGuid(), session = Guid.NewGuid();

        var outcome = await CallAsync(
            cards => cards.ListForReviewAsync(new ReviewCards(6, [Topic, other], [session])), HttpStatusCode.OK, """{"cards":[],"remainingDue":3}""", requests);

        Assert.Equal([$"GET /api/flashcards/cards/today?topicId={Topic}&topicId={other}&limit=6&sessionId={session} "], requests);
        Assert.Equal((CallResult.Ok, 0), (outcome.Result, outcome.Value!.Cards.Count));
    }

    private static string Problem(HttpStatusCode status) => $$"""{"status":{{(int)status}},"code":"reviewExpired","traceId":"{{TraceId}}"}""";

    private static async Task<CallOutcome<T>> CallAsync<T>(
        Func<HttpCards, Task<CallOutcome<T>>> call, HttpStatusCode status, string body, List<string>? requests = null)
    {
        using var http = new HttpClient(new Handler(async request =>
        {
            requests?.Add($"{request.Method} {request.RequestUri!.PathAndQuery} {(request.Content is null ? "" : await request.Content.ReadAsStringAsync())}");
            return new HttpResponseMessage(status)
            {
                Content = new StringContent(body, Encoding.UTF8, body.StartsWith('<') ? "text/html" : status == HttpStatusCode.OK ? "application/json" : "application/problem+json"),
            };
        }))
        {
            BaseAddress = new Uri("https://edvaniq.test/"),
        };
        return await call(new HttpCards(http));
    }

    private sealed class Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => answer(request);
    }
}