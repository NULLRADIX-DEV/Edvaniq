using System.Net;
using System.Text;

using Edvaniq.Client.Core;

namespace Edvaniq.Client.UnitTests;

// #435: changing, suspending and deleting one card
public sealed class HttpEditCardTests
{
    private const string TraceId = "4bf92f3577b34da6a3ce929d0e0e4736";

    private static readonly Guid Card = Guid.Parse("0b6f7a1e-6a5d-4a8e-9a11-2b9f1c3d4e01");

    private static readonly string Sent = $$"""
        {"id":"{{Card}}","topicId":"{{Guid.NewGuid()}}","front":"Wo?","back":"Eins\nZwei","origin":"mistake","suspended":true,"textChanged":true,"nextReviewNumber":3}
        """;

    [Theory]
    [InlineData(null, "null")]
    [InlineData("", "\"\"")]
    [InlineData("Darum", "\"Darum\"")]
    public async Task Edit_SendsTheText_AndBringsTheChangedCard(string? explanation, string sent)
    {
        var host = new Host(HttpStatusCode.OK, Sent);

        var outcome = await host.Cards().EditAsync(Card, new EditedCard("Wo?", "Eins\nZwei", explanation), TestContext.Current.CancellationToken);

        Assert.Equal([$$"""PUT /api/flashcards/cards/{{Card}} {"front":"Wo?","back":"Eins\nZwei","explanation":{{sent}}}"""], host.Asked);
        Assert.Equal(("Eins\nZwei", 2, true), (outcome.Value!.Back.Raw, outcome.Value.Back.Parts.Count, outcome.Value.TextChanged));
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 2)]
    public async Task Create_SendsTheCard_AndCountsItsDirections(bool both, int count)
    {
        var host = new Host(HttpStatusCode.Created, $$"""{"cards":[{{string.Join(',', Enumerable.Repeat(Sent, count))}}]}""");

        var outcome = await host.Cards().CreateAsync(new NewCard(Card, "Wo?", "Hier", both), TestContext.Current.CancellationToken);

        Assert.Equal(
            [$$"""POST /api/flashcards/cards {"topicId":"{{Card}}","front":"Wo?","back":"Hier","bothDirections":{{(both ? "true" : "false")}}}"""], host.Asked);
        Assert.Equal(CallOutcome<CreatedCards>.Ok(new CreatedCards(count)), outcome);
    }

    // Without a refusal nobody knows if the card was saved
    [Theory]
    [InlineData(HttpStatusCode.NotFound, CallResult.Rejected, TopicRefusal.TopicGone)]
    [InlineData(HttpStatusCode.Conflict, CallResult.Rejected, TopicRefusal.TopicHidden)]
    [InlineData(HttpStatusCode.ServiceUnavailable, CallResult.Failed, TopicRefusal.Unavailable)]
    [InlineData(HttpStatusCode.BadRequest, CallResult.Failed, TopicRefusal.Unavailable)]
    [InlineData(HttpStatusCode.Created, CallResult.Failed, null)]
    [InlineData(HttpStatusCode.GatewayTimeout, CallResult.Failed, null)]
    [InlineData(HttpStatusCode.Unauthorized, CallResult.SignedOut, null)]
    public async Task RefusedCard_SaysWhatIsKnown(HttpStatusCode status, CallResult result, TopicRefusal? refusal)
    {
        var host = new Host(status, """{"title":"Text","cards":[]}""", "application/problem+json");

        var outcome = await host.Cards().CreateAsync(new NewCard(Card, "Wo?", "Hier"), TestContext.Current.CancellationToken);

        Assert.Equal((result, refusal), (outcome.Result, outcome.Value?.Refusal));
    }

    [Fact]
    public async Task Suspend_AndResume_UseTheSameAddress()
    {
        var host = new Host(HttpStatusCode.OK, Sent);

        var outcome = await host.Cards().SuspendAsync(Card, true, TestContext.Current.CancellationToken);
        await host.Cards().SuspendAsync(Card, false, TestContext.Current.CancellationToken);

        Assert.True(outcome.Value!.Suspended);
        Assert.Equal([$"PUT /api/flashcards/cards/{Card}/suspended ", $"DELETE /api/flashcards/cards/{Card}/suspended "], host.Asked);
    }

    [Fact]
    public async Task Delete_NamesOnlyTheCard()
    {
        var host = new Host(HttpStatusCode.NoContent, "");

        var outcome = await host.Cards().DeleteAsync(Card, TestContext.Current.CancellationToken);

        Assert.Equal(CallResult.Ok, outcome.Result);
        Assert.Equal([$"DELETE /api/flashcards/cards/{Card} "], host.Asked);
    }

    [Fact]
    public async Task RefusedText_NamesItsFields()
    {
        var host = new Host(
            HttpStatusCode.BadRequest, """{"errors":{"front":["Die Frage ist leer."],"Back":["Zu lang."],"other":["Unbekannt."]}}""", "application/problem+json");

        var outcome = await host.Cards().EditAsync(Card, new EditedCard("", ""), TestContext.Current.CancellationToken);

        Assert.Equal(CallResult.Rejected, outcome.Result);
        Assert.Equal(
            new Dictionary<string, string> { [CardFields.Front] = "Die Frage ist leer.", [CardFields.Back] = "Zu lang." }, outcome.FieldErrors);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, CallResult.SignedOut, null)]
    [InlineData(HttpStatusCode.NotFound, CallResult.NotFound, null)]
    [InlineData(HttpStatusCode.BadRequest, CallResult.Failed, TraceId)]
    [InlineData(HttpStatusCode.Conflict, CallResult.Failed, TraceId)]
    [InlineData(HttpStatusCode.InternalServerError, CallResult.Failed, TraceId)]
    public async Task OtherAnswers(HttpStatusCode status, CallResult result, string? traceId)
    {
        var host = new Host(status, $$"""{"title":"Text","traceId":"{{TraceId}}"}""", "application/problem+json");

        var edited = await host.Cards().EditAsync(Card, new EditedCard("Wo?", "Hier"), TestContext.Current.CancellationToken);
        var suspended = await host.Cards().SuspendAsync(Card, true, TestContext.Current.CancellationToken);
        var deleted = await host.Cards().DeleteAsync(Card, TestContext.Current.CancellationToken);

        Assert.Equal([(result, traceId), (result, traceId), (result, traceId)],
            new[] { (edited.Result, edited.TraceId), (suspended.Result, suspended.TraceId), (deleted.Result, deleted.TraceId) });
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