using System.Net;
using System.Text;

using Edvaniq.Client.Core;

namespace Edvaniq.Client.UnitTests;

// #434: what the card list asks Flashcards for and how it reads the answers
public sealed class HttpCardsTests
{
    private const string TraceId = "4bf92f3577b34da6a3ce929d0e0e4736";

    private static readonly Guid Topic = Guid.Parse("5f0c4a3e-1b2d-4c5e-8f9a-0b1c2d3e4f50");
    private static readonly Guid Card = Guid.Parse("0b6f7a1e-6a5d-4a8e-9a11-2b9f1c3d4e01");
    private static readonly Guid Pair = Guid.Parse("6a1b2c3d-4e5f-4a6b-8c7d-9e0f1a2b3c4d");
    private static readonly Guid Document = Guid.Parse("1a2b3c4d-5e6f-4a7b-8c9d-0e1f2a3b4c5d");
    private static readonly Guid Section = Guid.Parse("4d5e6f7a-8b9c-4d0e-1f2a-3b4c5d6e7f80");

    [Fact]
    public async Task Counts_ComePerTopic()
    {
        var host = new Host(HttpStatusCode.OK, $$"""{"topics":[{"topicId":"{{Topic}}","cards":12,"suspended":2,"mistakes":3}]}""");

        var outcome = await host.Cards().CountAsync(TestContext.Current.CancellationToken);

        Assert.Equal("/api/flashcards/cards/counts", Assert.Single(host.Asked));
        Assert.Equal(new TopicCardCount(Topic, 12, 2, 3), Assert.Single(outcome.Value!));
    }

    [Fact]
    public async Task OwnCounts_ComePerTopic()
    {
        var host = new Host(HttpStatusCode.OK, $$"""{"topics":[{"topicId":"{{Topic}}","ownCards":4}]}""");

        var outcome = await host.Cards().CountOwnAsync(TestContext.Current.CancellationToken);

        Assert.Equal("/api/flashcards/cards/own-counts", Assert.Single(host.Asked));
        Assert.Equal(new OwnCardsOfTopic(Topic, 4), Assert.Single(outcome.Value!));
    }

    // The cursor goes back unchanged, whatever characters it has
    [Fact]
    public async Task Page_AsksForTopicOriginAndCursor()
    {
        var host = new Host(HttpStatusCode.OK, """{"cards":[],"nextCursor":"a+b/c="}""");

        var first = await host.Cards().PageAsync(Topic, cancellationToken: TestContext.Current.CancellationToken);
        await host.Cards().PageAsync(Topic, CardOrigins.Mistake, first.Value!.NextCursor, TestContext.Current.CancellationToken);

        Assert.Equal(
            [$"/api/flashcards/cards?topicId={Topic}", $"/api/flashcards/cards?topicId={Topic}&origin=mistake&cursor=a%2Bb%2Fc%3D"],
            host.Asked);
    }

    [Fact]
    public async Task Card_BringsEveryFieldTheAnswerHas()
    {
        var card = await ReadAsync("generated", "**Blatt**", more: $$"""
            ,"pairId":"{{Pair}}","dueOn":"2026-12-24","nextReviewNumber":4,"suspended":true,"textChanged":true,"explanation":"*Darum*",
            "source":{"documentId":"{{Document}}","sectionId":"{{Section}}","model":"m","promptVersion":"p"}
            """);

        Assert.Equal((Card, Topic, Pair, new DateOnly(2026, 12, 24), 4), (card.Id, card.TopicId, card.PairId!.Value, card.DueOn!.Value, card.NextReviewNumber));
        Assert.True(card.Suspended && card.TextChanged);
        Assert.Equal(new CardSource(Document, Section), card.Source);
        Assert.Equal("*Darum*", Assert.Single(card.Explanation!.Parts).RawMarkdown);
        Assert.Equal("**Blatt**", Assert.Single(card.Back.Parts).RawMarkdown);
        Assert.Null(card.Back.Plain);
    }

    [Fact]
    public async Task OwnCard_IsPlainText_WithoutExplanationAndSource()
    {
        var card = await ReadAsync("own", "**kein Markdown**\\nzweite Zeile");

        Assert.Equal("**kein Markdown**\nzweite Zeile", card.Back.Plain);
        Assert.Empty(card.Back.Parts);
        Assert.Equal((null, null, null, null), (card.Explanation, card.Source, card.PairId, card.DueOn));
    }

    [Fact]
    public async Task CardFromAQuestion_KeepsEachRightAnswerApart()
    {
        var card = await ReadAsync("mistake", "Wasser\\n\\nKohlendioxid");

        Assert.Equal(["Wasser", "Kohlendioxid"], card.Back.Parts.Select(part => part.RawMarkdown));
    }

    // The one place that says which cards show the report button
    [Theory]
    [InlineData("generated", false, true)]
    [InlineData("mistake", false, true)]
    [InlineData("own", false, false)]
    [InlineData("generated", true, false)]
    [InlineData("mistake", true, false)]
    [InlineData("own", true, false)]
    public async Task OnlyTextTheUserDidNotWrite_CanBeReported(string origin, bool textChanged, bool canReport)
    {
        var card = await ReadAsync(origin, "Blatt", more: $$""","nextReviewNumber":1,"suspended":false,"textChanged":{{(textChanged ? "true" : "false")}}""");

        Assert.Equal(canReport, card.CanReport);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, CallResult.SignedOut)]
    [InlineData(HttpStatusCode.TooManyRequests, CallResult.Limited)]
    [InlineData(HttpStatusCode.BadRequest, CallResult.Failed)]
    [InlineData(HttpStatusCode.BadGateway, CallResult.Failed)]
    public async Task Refused_SaysHow(HttpStatusCode status, CallResult result)
    {
        var host = new Host(status, $$"""{"title":"Zu viel","traceId":"{{TraceId}}"}""", "application/problem+json");

        var counts = await host.Cards().CountAsync(TestContext.Current.CancellationToken);
        var page = await host.Cards().PageAsync(Topic, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal((result, result), (counts.Result, page.Result));
        Assert.Equal(result == CallResult.Failed ? TraceId : null, page.TraceId);
        Assert.Equal(result == CallResult.Limited ? "Zu viel" : null, page.Problem?.Limit);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"cards":[{"id":"0b6f7a1e-6a5d-4a8e-9a11-2b9f1c3d4e01"}]}""")]
    [InlineData("<html></html>")]
    public async Task AnswerWithoutItsParts_DidNotGetThrough(string body)
    {
        var outcome = await new Host(HttpStatusCode.OK, body).Cards().PageAsync(Topic, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(CallResult.Failed, outcome.Result);
    }

    private static async Task<CardInfo> ReadAsync(
        string origin, string back, string more = ""","nextReviewNumber":1,"suspended":false,"textChanged":false""")
    {
        var host = new Host(HttpStatusCode.OK, $$"""
            {"cards":[{"id":"{{Card}}","topicId":"{{Topic}}","front":"Wo?","back":"{{back}}","origin":"{{origin}}"{{more}}}],"nextCursor":null}
            """);
        var outcome = await host.Cards().PageAsync(Topic, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Null(outcome.Value!.NextCursor);
        return Assert.Single(outcome.Value.Cards);
    }

    private sealed class Host(HttpStatusCode status, string body, string type = "application/json") : HttpMessageHandler
    {
        public List<string> Asked { get; } = [];

        public HttpCards Cards() => new(new HttpClient(this) { BaseAddress = new Uri("https://edvaniq.test/") });

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Asked.Add(request.RequestUri!.PathAndQuery);
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, type) });
        }
    }
}