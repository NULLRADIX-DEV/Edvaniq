using System.Net;
using System.Text;

using Edvaniq.Client.Core;

namespace Edvaniq.Client.UnitTests;

// #1218: cards without a topic, and how they get a new one
public sealed class HttpLooseCardsTests
{
    private const string TraceId = "4bf92f3577b34da6a3ce929d0e0e4736";

    private static readonly Guid Topic = Guid.Parse("5f0c4a3e-1b2d-4c5e-8f9a-0b1c2d3e4f50");

    private static readonly CardInfo Card = new(
        Guid.Parse("0b6f7a1e-6a5d-4a8e-9a11-2b9f1c3d4e01"), Guid.NewGuid(), CardText.Own("Wo *genau*?"), CardText.Own("Hier\n\nund da"), CardOrigins.Own);

    private static readonly string Sent = $$"""
        {"id":"{{Card.Id}}","topicId":"{{Topic}}","front":"Wo *genau*?","back":"Hier","origin":"own","suspended":true,"textChanged":false,"nextReviewNumber":3}
        """;

    [Fact]
    public async Task WithoutTopic_BringsTheWholeCount_AndTheOldestCards()
    {
        var host = new Host(HttpStatusCode.OK, $$"""{"count":240,"cards":[{{Sent}}]}""");

        var outcome = await host.Cards().WithoutTopicAsync(TestContext.Current.CancellationToken);

        Assert.Equal(["GET /api/flashcards/cards/without-topic "], host.Asked);
        Assert.Equal(240, outcome.Value!.Count);
        var card = Assert.Single(outcome.Value.Cards);
        Assert.Equal((Card.Id, "Wo *genau*?", true), (card.Id, card.Front.Plain, card.Suspended));
    }

    [Fact]
    public async Task AssignAll_SendsTheTopic_AndSaysHowManyMoved()
    {
        var host = new Host(HttpStatusCode.OK, """{"assigned":240}""");

        var outcome = await host.Cards().AssignAllAsync(Topic, TestContext.Current.CancellationToken);

        Assert.Equal([$$"""PUT /api/flashcards/cards/without-topic/topic {"topicId":"{{Topic}}"}"""], host.Asked);
        Assert.Equal(CallOutcome<MovedCards>.Ok(new MovedCards(240)), outcome);
    }

    // The same text to the letter, or Flashcards starts the history anew
    [Fact]
    public async Task Move_SendsTheTextUnchanged()
    {
        var host = new Host(HttpStatusCode.OK, Sent);

        var outcome = await host.Cards().MoveAsync(Card, Topic, TestContext.Current.CancellationToken);

        Assert.Equal(
            [$$"""PUT /api/flashcards/cards/{{Card.Id}} {"front":"Wo *genau*?","back":"Hier\n\nund da","topicId":"{{Topic}}"}"""], host.Asked);
        Assert.Equal(CallOutcome<MovedCards>.Ok(new MovedCards(1)), outcome);
    }

    // The page shows the answers as a list, Flashcards still gets them as they were
    [Fact]
    public async Task SeveralAnswers_MoveAsTheyWere()
    {
        var host = new Host(HttpStatusCode.OK, Sent);
        var card = Card with { Back = CardText.Answers("Eins \n\nZwei"), Origin = CardOrigins.Mistake };

        await host.Cards().MoveAsync(card, Topic, TestContext.Current.CancellationToken);

        Assert.Contains("""back":"Eins \n\nZwei""", Assert.Single(host.Asked), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, "topicNotFound", CallResult.Rejected, TopicRefusal.TopicGone)]
    [InlineData(HttpStatusCode.Conflict, "topicHidden", CallResult.Rejected, TopicRefusal.TopicHidden)]
    [InlineData(HttpStatusCode.ServiceUnavailable, null, CallResult.Failed, TopicRefusal.Unavailable)]
    [InlineData(HttpStatusCode.NotFound, null, CallResult.NotFound, null)]
    [InlineData(HttpStatusCode.Conflict, "somethingNew", CallResult.Failed, null)]
    [InlineData(HttpStatusCode.GatewayTimeout, null, CallResult.Failed, null)]
    [InlineData(HttpStatusCode.InternalServerError, null, CallResult.Failed, null)]
    [InlineData(HttpStatusCode.Unauthorized, null, CallResult.SignedOut, null)]
    public async Task Refusal_IsToldByStatusAndCode(HttpStatusCode status, string? code, CallResult result, TopicRefusal? refusal)
    {
        var body = $$"""{"title":"Text","code":{{(code is null ? "null" : $"\"{code}\"")}},"traceId":"{{TraceId}}"}""";
        var host = new Host(status, body, "application/problem+json");

        var one = await host.Cards().MoveAsync(Card, Topic, TestContext.Current.CancellationToken);
        var all = await host.Cards().AssignAllAsync(Topic, TestContext.Current.CancellationToken);

        Assert.Equal((result, refusal), (one.Result, one.Value?.Refusal));
        Assert.Equal(one, all);
        Assert.Equal(result == CallResult.Failed ? TraceId : null, one.TraceId);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("<html></html>")]
    public async Task OkWithoutAReadableAnswer_DidNotGetThrough(string body)
    {
        var host = new Host(HttpStatusCode.OK, body);

        Assert.Equal(CallResult.Failed, (await host.Cards().WithoutTopicAsync(TestContext.Current.CancellationToken)).Result);
        Assert.Equal(CallResult.Failed, (await host.Cards().AssignAllAsync(Topic, TestContext.Current.CancellationToken)).Result);
        Assert.Equal(CallResult.Failed, (await host.Cards().MoveAsync(Card, Topic, TestContext.Current.CancellationToken)).Result);
    }

    private sealed class Host(HttpStatusCode status, string body, string type = "application/json") : HttpMessageHandler
    {
        public List<string> Asked { get; } = [];

        public HttpCards Cards() => new(new HttpClient(this) { BaseAddress = new Uri("https://edvaniq.test/") });

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var sent = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            Asked.Add($"{request.Method} {request.RequestUri!.PathAndQuery} {sent}");
            return new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, type) };
        }
    }
}