using Bunit;

using Edvaniq.Client.Core;
using Edvaniq.Client.UI.Feedback;
using Edvaniq.Client.UI.Pages;

using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Client.UnitTests;

// The button that has cards written for a topic, with a word for every way it can go
public sealed class CardRequestTests : BunitContext
{
    private const string TraceId = "4bf92f3577b34da6a3ce929d0e0e4736";
    private const string Quota = "Dein Tageskontingent ist aufgebraucht.";

    private static readonly Guid Topic = Guid.Parse("5f0c4a3e-1b2d-4c5e-8f9a-0b1c2d3e4f50");
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);
    private static readonly CallOutcome<CardBatch> Nothing = new(CallResult.NotFound);

    private readonly FakeCards cards = new();
    private readonly FakeCardRequests requests = new();
    private int arrivals;

    public CardRequestTests()
    {
        Services.AddSingleton<ICards>(cards);
        Services.AddSingleton<ICardRequests>(requests);
        Services.AddSingleton(new SummaryPolling(TimeSpan.FromMilliseconds(10), TimeSpan.FromSeconds(30)));
        JSInterop.Mode = JSRuntimeMode.Loose;
    }

    [Fact]
    public void Idle_NamesTheTopic_AndAsksForNothingNew()
    {
        var view = Show();

        Assert.Equal("Karten erstellen zu „Photosynthese“", Button(view));
        Assert.Equal("", Status(view));
        Assert.Equal([Topic], requests.Read);
        Assert.Empty(requests.Requested);
    }

    [Fact]
    public void TopicWithCards_OffersMore() => Assert.StartsWith("Weitere Karten erstellen", Button(Show(hasCards: true)), StringComparison.Ordinal);

    [Fact]
    public void Press_WritesOnce_EvenWhenPressedTwice_AndKeepsItsButton()
    {
        requests.RequestGate = new();
        requests.OnGet(Nothing).OnGet(FakeCardRequests.Pending);
        var view = Show();

        view.Find("button").Click();
        view.Find("button").Click();

        Assert.Equal([Topic], requests.Requested);
        Assert.Equal("true", view.Find("button").GetAttribute("aria-disabled"));
        Assert.False(view.Find("button").HasAttribute("disabled"));
        Assert.Contains("Karten werden erstellt …", Status(view));

        requests.RequestGate.SetResult();
        Assert.True(SpinWait.SpinUntil(() => requests.Read.Count > 3, Wait));
        view.Find("button").Click();
        Assert.Single(requests.Requested);
    }

    [Theory]
    [InlineData(1, "1 neue Karte ist da.")]
    [InlineData(5, "5 neue Karten sind da.")]
    public void Ready_WaitsUntilFlashcardsHasThem(int count, string sentence)
    {
        requests.OnGet(Nothing).OnGet(FakeCardRequests.Pending).OnGet(FakeCardRequests.Ready(count));
        cards.Counts(new TopicCardCount(Topic, 3, 0, 0)).Counts(new TopicCardCount(Topic, 3, 0, 0)).Counts(new TopicCardCount(Topic, 3 + count, 0, 0));
        var view = Show();

        view.Find("button").Click();

        view.WaitForAssertion(() => Assert.Equal(sentence, Status(view)), Wait);
        SpinWait.SpinUntil(() => arrivals > 0, Wait);
        Assert.Equal(1, arrivals);
        Assert.StartsWith("Weitere Karten erstellen", Button(view), StringComparison.Ordinal);
        Assert.Null(view.Find("button").GetAttribute("aria-disabled"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Ready_ButNotInTheListYet_SaysSo(bool counted)
    {
        requests.OnGet(Nothing).OnGet(FakeCardRequests.Ready(5));
        cards.Counts(counted ? CallOutcome<IReadOnlyList<TopicCardCount>>.Ok([]) : CallOutcome<IReadOnlyList<TopicCardCount>>.Failed());
        var view = Show();

        view.Find("button").Click();

        view.WaitForAssertion(() => Assert.Equal("Die Karten sind fertig und erscheinen gleich in deiner Kartenliste.", Status(view)), Wait);
        Assert.Equal(0, arrivals);
    }

    [Fact]
    public void NothingNew_IsNoError()
    {
        requests.OnGet(Nothing).OnGet(FakeCardRequests.Ready(0));
        var view = Show();

        view.Find("button").Click();

        view.WaitForAssertion(() => Assert.Contains("Aus deinem Material gibt es gerade keine neuen Karten.", Status(view)), Wait);
        Assert.Empty(view.FindAll(".notice-error"));
        Assert.Equal(0, arrivals);
    }

    [Theory]
    [InlineData("Die KI hat keine brauchbaren Karten geliefert. Versuch es noch einmal.", "Die KI hat keine brauchbaren Karten geliefert. Versuch es noch einmal.")]
    [InlineData(null, FeedbackTexts.CardRequest.FailedHint)]
    public void Failed_SaysWhy_AndTriesAgain(string? reason, string sentence)
    {
        requests.OnGet(Nothing).OnGet(FakeCardRequests.Failed(reason));
        var view = Show();
        view.Find("button").Click();
        view.WaitForAssertion(() => Assert.Equal($"Die Karten ließen sich nicht erstellen. {sentence}", Status(view)), Wait);
        Assert.StartsWith("Noch einmal", Button(view), StringComparison.Ordinal);

        view.Find("button").Click();

        view.WaitForAssertion(() => Assert.Equal(2, requests.Requested.Count), Wait);
    }

    public static TheoryData<CallResult, string?, string, string> Refusals => new()
    {
        { CallResult.NotReady, "Zu diesem Thema gibt es noch kein Material, aus dem Karten entstehen können.", "Zu diesem Thema gibt es noch kein Material, aus dem Karten entstehen können.", "Karten erstellen" },
        { CallResult.Limited, Quota, Quota, "Noch einmal" },
        { CallResult.Limited, null, FeedbackTexts.Limit.Reached, "Noch einmal" },
        { CallResult.NotFound, null, "Dieses Thema gibt es nicht oder nicht mehr.", "Karten erstellen" },
    };

    [Theory]
    [MemberData(nameof(Refusals))]
    public void Refused_SaysItsOwnSentence_NotThatTheConnectionFailed(CallResult result, string? message, string sentence, string button)
    {
        requests.OnRequest(new(result, Messages: message is null ? [] : [message]));
        var view = Show();

        view.Find("button").Click();

        view.WaitForAssertion(() => Assert.Equal(sentence, Status(view)), Wait);
        Assert.Empty(view.FindAll(".connection-problem"));
        Assert.StartsWith(button, Button(view), StringComparison.Ordinal);
        Assert.Single(requests.Read);
    }

    [Fact]
    public void LostRequest_IsAConnectionProblem_AndCanBeSentAgain()
    {
        requests.OnRequest(CallOutcome<CardBatch>.Failed(TraceId)).OnRequest(FakeCardRequests.Pending);
        var view = Show();
        view.Find("button").Click();
        view.WaitForAssertion(() => Assert.Contains("Die Karten ließen sich gerade nicht erstellen.", Status(view)), Wait);
        Assert.Contains(TraceId, view.Find("[role=status]").TextContent);

        view.Find("button").Click();

        view.WaitForAssertion(() => Assert.Equal(2, requests.Requested.Count), Wait);
    }

    // Asking again could start a second round, so it only looks
    [Fact]
    public void LostWhileWriting_LooksAgain_WithoutANewRequest()
    {
        requests.OnGet(Nothing).OnGet(CallOutcome<CardBatch>.Failed()).OnGet(FakeCardRequests.Ready(0));
        var view = Show();
        view.Find("button").Click();
        view.WaitForAssertion(() => Assert.Contains("Gerade ist nicht zu sehen, ob die Karten fertig sind.", Status(view)), Wait);
        Assert.StartsWith("Noch einmal prüfen", Button(view), StringComparison.Ordinal);

        view.Find("button").Click();

        view.WaitForAssertion(() => Assert.Contains("keine neuen Karten", Status(view)), Wait);
        Assert.Single(requests.Requested);
    }

    [Fact]
    public void MaterialDeletedMeanwhile_SaysSo()
    {
        var view = Show();

        view.Find("button").Click();

        view.WaitForAssertion(() => Assert.Contains("Das Material zu diesem Thema hat sich inzwischen geändert.", Status(view)), Wait);
    }

    [Fact]
    public void ReadLimit_WaitsAsTold_AndGoesOn()
    {
        requests.OnGet(Nothing).OnGet(new(CallResult.Limited, RetryAfter: TimeSpan.FromMilliseconds(20))).OnGet(FakeCardRequests.Ready(0));
        var view = Show();

        view.Find("button").Click();

        view.WaitForAssertion(() => Assert.Contains("keine neuen Karten", Status(view)), Wait);
    }

    [Fact]
    public void TakesLong_StopsAsking_AndLooksOnRequest()
    {
        Services.AddSingleton(new SummaryPolling(TimeSpan.FromMilliseconds(10), TimeSpan.FromMilliseconds(50)));
        requests.OnGet(FakeCardRequests.Pending);
        var view = Show();
        view.WaitForAssertion(() => Assert.Contains("Das Erstellen dauert gerade länger.", Status(view)), Wait);
        var asked = requests.Read.Count;

        view.Find("button").Click();

        Assert.True(SpinWait.SpinUntil(() => requests.Read.Count > asked, Wait));
        Assert.Empty(requests.Requested);
    }

    [Fact]
    public void RoundFromAnEarlierVisit_IsFollowed()
    {
        requests.OnGet(FakeCardRequests.Pending).OnGet(FakeCardRequests.Ready(2));
        cards.Counts().Counts(new TopicCardCount(Topic, 2, 0, 0));

        var view = Show();

        view.WaitForAssertion(() => Assert.Equal("2 neue Karten sind da.", Status(view)), Wait);
        Assert.Empty(requests.Requested);
    }

    [Theory]
    [InlineData(10, true)]
    [InlineData(120, false)]
    public void EarlierFailure_ShowsOnlyWhileItIsNews(int minutes, bool shown)
    {
        requests.OnGet(FakeCardRequests.Failed(Quota, DateTime.UtcNow.AddMinutes(-minutes)));

        Assert.Equal(shown, Status(Show()).Contains(Quota, StringComparison.Ordinal));
    }

    [Fact]
    public void EarlierSuccess_SaysNothing()
    {
        requests.OnGet(FakeCardRequests.Ready(3));

        Assert.Equal("", Status(Show()));
    }

    [Fact]
    public void Leaving_StopsAsking()
    {
        requests.OnGet(FakeCardRequests.Pending);
        var view = Show();
        Assert.True(SpinWait.SpinUntil(() => requests.Read.Count > 2, Wait));

        view.Instance.Dispose();
        var asked = requests.Read.Count;

        Thread.Sleep(100);
        Assert.InRange(requests.Read.Count, asked, asked + 1);
    }

    private IRenderedComponent<CardRequest> Show(bool hasCards = false) => Render<CardRequest>(parameters => parameters
        .Add(view => view.TopicId, Topic)
        .Add(view => view.Name, "Photosynthese")
        .Add(view => view.HasCards, hasCards)
        .Add(view => view.OnArrived, () => arrivals++));

    private static string Button(IRenderedComponent<CardRequest> view) => Words(view.Find("button").TextContent);

    private static string Status(IRenderedComponent<CardRequest> view) =>
        Words(string.Join(' ', view.FindAll("[role=status] p").Select(line => line.TextContent)));

    private static string Words(string text) => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}