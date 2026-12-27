using Bunit;

using Edvaniq.Client.Core;
using Edvaniq.Client.UI.Feedback;
using Edvaniq.Client.UI.Pages;

using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Client.UnitTests;

// #443: learning cards from the first question to the empty state
public sealed class LearnCardsTests : BunitContext
{
    private const string TraceId = "4bf92f3577b34da6a3ce929d0e0e4736";

    private static readonly Guid Topic = Guid.NewGuid();
    private const string FirstFront = "Wo läuft die Lichtreaktion ab?";
    private const string FirstBack = "In der Thylakoidmembran.";
    private const string FirstExplanation = "Dort sitzt das Chlorophyll.";
    private const string SecondFront = "Was entsteht im Calvin-Zyklus?";
    private const string SecondBack = "Zucker.";
    private static readonly CardInfo First = Card(FirstFront, FirstBack) with { Explanation = CardText.Markdown(FirstExplanation) };
    private static readonly CardInfo Second = Card(SecondFront, SecondBack);

    private const string LimitHint =
        "Du hast die neuen Karten für heute geschafft. In kleinen Portionen bleiben sie besser im Kopf, morgen kommen wieder neue dazu.";

    private readonly FakeCards cards = new();
    private readonly FakeTopicDirectory directory = new();
    private readonly FakeReturnSignal returns = new();
    private readonly ManualTime time = new();

    public LearnCardsTests()
    {
        Services.AddSingleton<ICards>(cards);
        Services.AddSingleton<ICardRequests>(new FakeCardRequests());
        Services.AddSingleton<ITopicDirectory>(directory);
        Services.AddSingleton<ISources>(new FakeSources());
        Services.AddSingleton<IReturnSignal>(returns);
        Services.AddSingleton<TimeProvider>(time);
        Services.AddSingleton<ILearningMaterial>(new FakeLearningMaterial().Topics(new TopicInfo(Topic, "Photosynthese", [])));
        JSInterop.Mode = JSRuntimeMode.Loose;
    }

    [Fact]
    public void Card_ShowsOnlyTheQuestion_UntilItIsTurned()
    {
        cards.Today(0, First, Second);
        var page = Open();

        Assert.Equal("Karten lernen", page.Find("h1").TextContent);
        Assert.Equal("Noch 2 Karten", page.Find(".card-left").TextContent);
        Assert.Equal(FeedbackTexts.LearnCards.Ready, page.Find(".cards-status").TextContent.Trim());
        Assert.Contains(FirstFront, page.Markup);
        Assert.Equal($"Karte melden: {FirstFront}", page.Find(".report-open").GetAttribute("aria-label"));
        foreach (var hidden in new[] { FirstBack, FirstExplanation, "Photosynthese", "Nochmal", SecondFront })
        {
            Assert.DoesNotContain(hidden, page.Markup);
        }

        page.Find(".card-reveal").Click();

        Assert.Contains(FirstBack, page.Markup);
        Assert.Contains(FirstExplanation, page.Markup);
        Assert.Contains("Photosynthese", page.Markup);
        Assert.Empty(page.FindAll(".card-reveal"));
        Assert.Equal(["Nochmal", "Schwer", "Gut", "Leicht"], page.FindAll(".card-rate").Select(button => button.TextContent.Trim()));
        Assert.Equal("Wie gut wusstest du es?", page.Find($"#{page.Find(".card-rating").GetAttribute("aria-labelledby")}").TextContent);
        Assert.Equal(ReferenceId(page.Find(".card-back")), Focused());
        Assert.Empty(cards.Reviewed);
    }

    [Fact]
    public void Source_StaysHidden_UntilTheCardIsTurned()
    {
        cards.Today(0, First with { Source = new CardSource(Guid.NewGuid(), Guid.NewGuid()) });
        var page = Open();
        Assert.NotNull(page.Find(".ai-note"));
        Assert.DoesNotContain("Quelle", page.Markup);

        page.Find(".card-reveal").Click();

        Assert.Contains("Quelle", page.Find(".card-origin").TextContent);
    }

    // The line grows with each card that is through, one rated "again" isn't
    [Fact]
    public void Track_FollowsTheCardsLeft()
    {
        cards.Today(0, First, Second);
        var page = Open();
        Assert.Equal(("0", "2"), Track(page));

        page.Find(".card-reveal").Click();
        page.Find("[data-rating=Good]").Click();

        Assert.Equal(("1", "2"), Track(page));

        static (string?, string?) Track(IRenderedComponent<LearnCards> page) =>
            (page.Find(".card-track").GetAttribute("value"), page.Find(".card-track").GetAttribute("max"));
    }

    [Fact]
    public void OwnCard_HasNoAiLabel()
    {
        cards.Today(0, First with { Origin = CardOrigins.Own });

        Assert.Empty(Open().FindAll(".ai-note, [data-ai-generated]"));
    }

    [Fact]
    public void QuestionFromTheAi_CarriesTheMark()
    {
        cards.Today(0, First);

        Assert.Equal(FirstFront, Assert.Single(Open().FindAll("[data-ai-generated=true]")).TextContent.Trim());
    }

    [Theory]
    [InlineData("Hard", CardRating.Hard)]
    [InlineData("Good", CardRating.Good)]
    [InlineData("Easy", CardRating.Easy)]
    public void Rating_IsSentWithTheTime_AndTheNextCardShows(string button, CardRating rating)
    {
        cards.Today(0, First, Second);
        var page = Open();
        time.Advance(TimeSpan.FromSeconds(4));
        page.Find(".card-reveal").Click();
        time.Advance(TimeSpan.FromSeconds(2));

        page.Find($"[data-rating={button}]").Click();

        Assert.Equal([new CardReview(First.Id, 1, rating, 6000)], cards.Reviewed);
        Assert.Contains(SecondFront, page.Markup);
        Assert.DoesNotContain(SecondBack, page.Markup);
        Assert.Equal("Noch 1 Karte", page.Find(".card-left").TextContent);
        Assert.Equal(ReferenceId(page.Find("#card-front-heading")), Focused());
    }

    [Fact]
    public void Again_BringsTheCardBackAtTheEnd_AndItCountsAsOneCard()
    {
        cards.Today(0, First, Second);
        var page = Open();

        Rate(page, "Again");
        Rate(page, "Good");
        Assert.Contains(FirstFront, page.Markup);
        Assert.DoesNotContain(FirstBack, page.Markup);
        Rate(page, "Good");

        Assert.Equal([(First.Id, 1), (Second.Id, 1), (First.Id, 2)], cards.Reviewed.Select(review => (review.CardId, review.Number)));
        Assert.Contains("Du hast 2 Karten gelernt.", page.Find(".cards-done").TextContent);
    }

    // The last card can come back over and over, the way out has to be there
    [Fact]
    public void Again_OnTheLastCard_ShowsItAnew_WithAWayOut()
    {
        cards.Today(0, First);
        var page = Open();

        Rate(page, "Again");

        Assert.NotNull(page.Find(".card-reveal"));
        Assert.Equal(ReferenceId(page.Find("#card-front-heading")), Focused());
        Assert.Equal(("Zum Tagesplan", ""), (page.Find(".cards-plan a").TextContent, page.Find(".cards-plan a").GetAttribute("href")));
    }

    // Another tab was faster, its rating counts
    [Fact]
    public void StoredRating_Decides_NotThePressedOne()
    {
        cards.Today(0, First).Review(CallOutcome<ReviewedCard>.Ok(new ReviewedCard(CardRating.Good, 2)));
        var page = Open();

        Rate(page, "Again");

        Assert.Contains("Du hast 1 Karte gelernt.", page.Find(".cards-done").TextContent);
    }

    [Fact]
    public void RatingFromLongAgo_GoesOnWithoutAWord()
    {
        cards.Today(0, First, Second).Review(new CallOutcome<ReviewedCard>(CallResult.Rejected));
        var page = Open();

        Rate(page, "Again");

        Assert.Contains(SecondFront, page.Markup);
        Assert.Equal("Noch 1 Karte", page.Find(".card-left").TextContent);
    }

    [Fact]
    public void WithoutConnection_TheCardStays_AndTheSecondTrySendsTheSame()
    {
        cards.Today(0, First, Second).Review(CallOutcome<ReviewedCard>.Failed(TraceId));
        var page = Open();
        page.Find(".card-reveal").Click();
        time.Advance(TimeSpan.FromSeconds(5));
        page.Find("[data-rating=Good]").Click();

        var alert = page.Find(".learn-card > [role=alert]").TextContent;
        Assert.Contains("Deine Bewertung ist nicht angekommen.", alert);
        Assert.Contains("Wähl noch einmal, sie zählt nur einmal.", alert);
        Assert.Contains(TraceId, alert);
        Assert.Contains(FirstBack, page.Markup);

        time.Advance(TimeSpan.FromMinutes(3));
        page.Find("[data-rating=Good]").Click();

        Assert.Equal(2, cards.Reviewed.Count);
        Assert.Equal(cards.Reviewed[0], cards.Reviewed[1]);
        Assert.Contains(SecondFront, page.Markup);
    }

    [Fact]
    public void Limit_ShowsItsOwnSentence_AndTheCardStays()
    {
        cards.Today(0, First).Review(new CallOutcome<ReviewedCard>(CallResult.Limited, Messages: ["Warte kurz."]));
        var page = Open();

        Rate(page, "Good");

        var alert = page.Find(".learn-card > [role=alert]").TextContent;
        Assert.Contains("Warte kurz.", alert);
        Assert.DoesNotContain("Wähl noch einmal", alert);
        Assert.Contains(FirstBack, page.Markup);
    }

    [Fact]
    public async Task DoubleClick_SendsOnce()
    {
        cards.Today(0, First, Second);
        cards.ReviewGate = new TaskCompletionSource();
        var page = Open();
        await page.Find(".card-reveal").ClickAsync();

        var rating = page.Find("[data-rating=Good]").ClickAsync();
        Assert.Equal("Wird gespeichert …", page.Find("[data-rating=Good]").TextContent.Trim());
        await page.Find("[data-rating=Good]").ClickAsync();
        await page.Find("[data-rating=Easy]").ClickAsync();
        cards.ReviewGate.SetResult();
        await rating;

        Assert.Single(cards.Reviewed);
        Assert.Contains(SecondFront, page.Markup);
    }

    [Fact]
    public void LoginEnded_LeavesTheCardWithoutAnError()
    {
        cards.Today(0, First).Review(CallOutcome<ReviewedCard>.SignedOut);
        var page = Open();

        Rate(page, "Good");

        Assert.Contains(FirstBack, page.Markup);
        Assert.Empty(page.FindAll(".connection-problem"));
    }

    [Fact]
    public void CardThatIsGone_SaysSo_AndGoesOn()
    {
        cards.Today(0, First, Second).Review(new CallOutcome<ReviewedCard>(CallResult.NotFound));
        var page = Open();

        Rate(page, "Good");

        Assert.Equal("Diese Karte gibt es nicht mehr.", page.Find("#card-removed-heading").TextContent);
        Assert.Equal(ReferenceId(page.Find("#card-removed-heading")), Focused());
        Assert.Equal("Nächste Karte", page.Find(".card-next").TextContent.Trim());

        page.Find(".card-next").Click();

        Assert.Contains(SecondFront, page.Markup);
    }

    [Fact]
    public void ReportedCard_TakesTheOtherDirectionAlong()
    {
        var pair = Guid.NewGuid();
        cards.Today(0, First with { PairId = pair }, Second, Card("Umgekehrt", "Rückseite") with { PairId = pair });
        var page = Open();

        Report(page);

        Assert.Equal([(First.Id, ReportReason.Wrong)], cards.Flagged);
        Assert.Equal("Du hast diese Karte gemeldet.", page.Find("#card-removed-heading").TextContent);
        Assert.DoesNotContain(FirstFront, page.Markup);
        Assert.Equal(ReferenceId(page.Find("#card-removed-heading")), Focused());

        page.Find(".card-next").Click();

        Assert.Contains(SecondFront, page.Markup);
        Assert.Equal("Noch 1 Karte", page.Find(".card-left").TextContent);
        Assert.Empty(cards.Reviewed);
    }

    [Fact]
    public void LastCardReported_EndsWithoutCountingZero()
    {
        cards.Today(0, First).Today(0, Second);
        var page = Open();
        Report(page);
        Assert.Equal("Weiter", page.Find(".card-next").TextContent.Trim());

        page.Find(".card-next").Click();

        Assert.Equal("Keine Karte mehr übrig.", page.Find("#cards-done-heading").TextContent);
        Assert.DoesNotContain("gelernt", page.Find(".cards-done").TextContent);
        Assert.Equal(ReferenceId(page.Find("#cards-done-heading")), Focused());
        page.Find(".cards-done button").Click();
        Assert.Contains(SecondFront, page.Markup);
    }

    // The rating ends the round while the report still waits for it
    [Fact]
    public async Task ReportDuringTheLastRating_StillGetsThrough()
    {
        cards.Today(0, First);
        cards.ReviewGate = new TaskCompletionSource();
        var page = Open();
        await page.Find(".card-reveal").ClickAsync();
        var rating = page.Find("[data-rating=Good]").ClickAsync();
        await page.Find(".report-open").ClickAsync();
        var report = page.Find("[data-report=wrong]").ClickAsync();
        Assert.Empty(cards.Flagged);

        cards.ReviewGate.SetResult();
        await Task.WhenAll(rating, report);

        Assert.Equal([(First.Id, ReportReason.Wrong)], cards.Flagged);
        Assert.Equal("Runde geschafft.", page.Find("#cards-done-heading").TextContent);
    }

    [Theory]
    [InlineData("own", false)]
    [InlineData("generated", true)]
    public void OnlyTextTheTeamMaySee_CanBeReported(string origin, bool changed)
    {
        cards.Today(0, First with { Origin = origin, TextChanged = changed });

        Assert.Empty(Open().FindAll(".report-open"));
    }

    [Fact]
    public void RoundDone_GoesOnWithTheNextCards()
    {
        cards.Today(1, First).Today(0, Second);
        var page = Open();

        Rate(page, "Good");

        Assert.Equal("Runde geschafft.", page.Find("#cards-done-heading").TextContent);
        Assert.Equal(ReferenceId(page.Find("#cards-done-heading")), Focused());
        page.Find(".cards-done button").Click();
        Assert.Contains(SecondFront, page.Markup);
        Assert.Equal(ReferenceId(page.Find("#card-front-heading")), Focused());
    }

    // the first look moves no focus, so only the status can say it
    [Theory]
    [InlineData(0, false, "Alles erledigt.")]
    [InlineData(0, true, "Zu diesem Thema gibt es noch keine Karten.")]
    [InlineData(7, false, "Für heute genug.")]
    public void NothingToLearn_IsAnnounced_UnlessItTakesTheFocus(int remaining, bool withoutCards, string text)
    {
        cards.Today(remaining).Today(remaining);
        cards.Counts(new TopicCardCount(withoutCards ? Guid.NewGuid() : Topic, 1, 0, 0));
        var page = Open(Topic);

        Assert.Equal(text, page.Find("#cards-done-heading").TextContent);
        Assert.Equal(text, page.Find(".cards-status").TextContent.Trim());

        if (remaining > 0)
        {
            var focused = FocusCalls().Count();
            page.Find(".cards-done button").Click();
            Assert.Equal(focused + 1, FocusCalls().Count());
            Assert.Equal("", page.Find(".cards-status").TextContent.Trim());
        }
    }

    [Fact]
    public void NothingDue_LeadsToThePlan()
    {
        cards.Counts(new TopicCardCount(Topic, 1, 1, 0));
        var page = Open();

        Assert.Equal("Alles erledigt.", page.Find("#cards-done-heading").TextContent);
        Assert.Contains("Gerade ist keine Karte fällig. Mach mit deinem Tagesplan weiter.", page.Find(".cards-done").TextContent);
        Assert.Empty(page.FindAll(".cards-done button"));
        Assert.Equal(("Zum Tagesplan", ""), (page.Find(".cards-done a").TextContent, page.Find(".cards-done a").GetAttribute("href")));
    }

    // Nothing was done here, so nothing is praised
    [Fact]
    public void WithoutAnyCards_SaysSo_AndLeadsToWhereTheyAreMade()
    {
        var page = Open();

        Assert.Equal("Du hast noch keine Karten.", page.Find("#cards-done-heading").TextContent);
        Assert.Contains("Karten entstehen aus deinem Material.", page.Find(".cards-done").TextContent);
        Assert.Equal([("Karten erstellen", "karten"), ("Zum Tagesplan", "")], Ways(page));
    }

    [Fact]
    public void WithoutAnyTopics_LeadsToThem()
    {
        Services.AddSingleton<ILearningMaterial>(new FakeLearningMaterial().Topics());

        Assert.Equal([("Zu den Themen", "themen"), ("Zum Tagesplan", "")], Ways(Open()));
    }

    [Fact]
    public void TopicWithoutCards_SaysSo_AndLeadsToPractice()
    {
        cards.Counts(new TopicCardCount(Guid.NewGuid(), 3, 0, 0));
        var page = Open(Topic);

        Assert.Equal("Zu diesem Thema gibt es noch keine Karten.", page.Find("#cards-done-heading").TextContent);
        Assert.Equal([("Üben", $"themen/{Topic:D}/ueben"), ("Zum Tagesplan", "")], Ways(page));
        Assert.StartsWith("Karten erstellen", page.Find(".cards-done .card-request-button").TextContent.Trim(), StringComparison.Ordinal);
    }

    [Fact]
    public void TopicWithoutCards_GoesOnWithTheNewOnes()
    {
        Services.AddSingleton(new SummaryPolling(TimeSpan.FromMilliseconds(10), TimeSpan.FromSeconds(10)));
        Services.AddSingleton<ICardRequests>(new FakeCardRequests().OnGet(new(CallResult.NotFound)).OnGet(FakeCardRequests.Ready(1)));
        cards.Counts().Counts().Counts(new TopicCardCount(Topic, 1, 0, 0));
        cards.Today(0).Today(0, Card("Neu?", "Ja."));
        var page = Open(Topic);

        page.Find(".card-request-button").Click();

        page.WaitForAssertion(() => Assert.Contains("Neu?", page.Markup), TimeSpan.FromSeconds(10));
        Assert.Empty(page.FindAll(".card-request"));
    }

    [Fact]
    public void TopicWithNothingDue_IsDone()
    {
        cards.Counts(new TopicCardCount(Topic, 3, 0, 0));

        Assert.Equal("Alles erledigt.", Open(Topic).Find("#cards-done-heading").TextContent);
    }

    [Fact]
    public void CountFailed_KeepsTheUsualSentence()
    {
        cards.Counts(CallOutcome<IReadOnlyList<TopicCardCount>>.Failed(TraceId));
        var page = Open(Topic);

        Assert.Equal("Alles erledigt.", page.Find("#cards-done-heading").TextContent);
        Assert.Empty(page.FindAll(".connection-problem"));
    }

    // Cards are still due, "all done" would be wrong
    [Fact]
    public void BudgetUsedUp_OffersMore_AndThenOnlyNewCardsAreLeft()
    {
        cards.Today(7).Today(7, First).Today(6).Today(6);
        var page = Open();
        Assert.Equal("Für heute genug.", page.Find("#cards-done-heading").TextContent);
        Assert.Contains("Die übrigen Karten bleiben fällig", page.Find(".cards-done").TextContent);

        page.Find(".cards-done button").Click();
        Assert.Contains(FirstFront, page.Markup);
        Rate(page, "Good");
        page.Find(".cards-done button").Click();
        var focused = FocusCalls().Count();
        page.Find(".cards-done button").Click();

        Assert.Equal([(null, null), (null, 20), (null, null), (null, 20)], cards.Listed);
        Assert.Contains(LimitHint, page.Find(".cards-done").TextContent);
        Assert.Empty(page.FindAll(".cards-done button"));
        Assert.Equal(focused + 1, FocusCalls().Count());
    }

    // #445: the reviews come although the limit is reached, then the hint says why nothing new does
    [Fact]
    public void NewCardLimitReached_SaysSo_AfterTheLastReview()
    {
        cards.TodayAtTheLimit(6, First).TodayAtTheLimit(6).TodayAtTheLimit(6);
        var page = Open();
        Assert.Contains(FirstFront, page.Markup);
        Rate(page, "Good");

        var focused = FocusCalls().Count();
        page.Find(".cards-done button").Click();

        Assert.Equal("Für heute genug.", page.Find("#cards-done-heading").TextContent);
        Assert.Contains(LimitHint, page.Find(".cards-done").TextContent);
        Assert.Empty(page.FindAll(".cards-done button"));
        Assert.Equal([("Zum Tagesplan", "")], Ways(page));
        Assert.Equal(focused + 1, FocusCalls().Count());
        Assert.Equal([(null, null), (null, null), (null, 20)], cards.Listed);
    }

    // Budget and limit both used up, the reviews still due stay in reach
    [Fact]
    public void NewCardLimitReached_WithReviewsLeft_OffersThem()
    {
        cards.TodayAtTheLimit(7).TodayAtTheLimit(6, First).TodayAtTheLimit(6, First);
        var page = Open(Topic);

        Assert.DoesNotContain(LimitHint, page.Markup);
        Assert.Contains("Die übrigen Karten bleiben fällig", page.Find(".cards-done").TextContent);
        page.Find(".cards-done button").Click();

        Assert.Contains(FirstFront, page.Markup);
        Assert.Equal([(Topic, null), (Topic, 20), (Topic, 20)], cards.Listed);
    }

    // Nobody knows what is left then, so the limit isn't claimed
    [Fact]
    public void NewCardLimitReached_AskingFails_KeepsTheWayOn()
    {
        cards.TodayAtTheLimit(7).Today(CallOutcome<TodaysCards>.Failed(TraceId));
        var page = Open();

        Assert.DoesNotContain(LimitHint, page.Markup);
        Assert.Equal("Weiterlernen", page.Find(".cards-done button").TextContent);
        Assert.Empty(page.FindAll(".connection-problem"));
    }

    [Fact]
    public void NewCardLimitReached_WaitsForTheAnswer_BeforeItSaysAnything()
    {
        TaskCompletionSource first = new(), second = new();
        cards.TodayAtTheLimit(7).TodayAtTheLimit(7);
        cards.ListGates.Enqueue(first);
        cards.ListGates.Enqueue(second);
        var page = Open();

        first.SetResult();
        page.WaitForAssertion(() => Assert.Equal(2, cards.Listed.Count));
        page.Render();

        Assert.Contains("Karten werden geladen …", page.Find(".cards-status").TextContent);
        Assert.Empty(page.FindAll(".cards-done"));

        second.SetResult();
        page.WaitForAssertion(() => Assert.Contains(LimitHint, page.Find(".cards-done").TextContent));
        Assert.Empty(page.FindAll(".loading"));
    }

    [Fact]
    public void LoadFailed_TriesAgain()
    {
        cards.Today(CallOutcome<TodaysCards>.Failed(TraceId)).Today(0, First);
        var page = Open();
        Assert.Contains("Die Karten ließen sich gerade nicht laden.", page.Find(".cards-status").TextContent);

        page.Find(".state-actions button").Click();

        Assert.Contains(FirstFront, page.Markup);
        Assert.Empty(page.FindAll(".connection-problem"));
        Assert.Equal(ReferenceId(page.Find("#card-front-heading")), Focused());
    }

    [Fact]
    public void Topic_AsksOnlyForItsCards_AndIsNamed()
    {
        cards.Today(0, First);

        var page = Open(Topic);

        Assert.Equal("Karten zu „Photosynthese“", page.Find("h1").TextContent);
        Assert.Equal([(Topic, null)], cards.Listed);
    }

    // The answer for the old topic comes late and must not stay
    [Fact]
    public async Task OtherTopicWhileLoading_ShowsItsOwnCards()
    {
        var other = Guid.NewGuid();
        var gate = new TaskCompletionSource();
        cards.ListGates.Enqueue(gate);
        cards.Today(0, First).Today(0, Second);
        var page = Open(Topic);

        page.Render(parameters => parameters.Add(p => p.TopicId, other));
        await page.InvokeAsync(gate.SetResult);

        page.WaitForAssertion(() => Assert.Contains(SecondFront, page.Markup));
        Assert.DoesNotContain(FirstFront, page.Markup);
        Assert.Equal([(Topic, null), (other, null)], cards.Listed);
    }

    [Fact]
    public void BackOnThePage_AsksAgain_ButNeverDuringARound()
    {
        cards.Today(0).Today(0, First);
        var page = Open();

        returns.Return();
        page.WaitForAssertion(() => Assert.Contains(FirstFront, page.Markup));
        time.Advance(TimeSpan.FromMinutes(1));
        page.Find(".card-reveal").Click();
        returns.Return();

        Assert.Equal(2, cards.Listed.Count);
        Assert.Contains(FirstBack, page.Markup);
    }

    [Fact]
    public void Prerendered_AsksNobody()
    {
        SetRendererInfo(new RendererInfo("Static", isInteractive: false));

        Assert.Equal("Karten lernen", Render<LearnCards>().Find("h1").TextContent);
        Assert.Empty(cards.Listed);
    }

    // The planned session hands over its cards and hears how many were learned
    [Fact]
    public void Run_TakesItsCardsFromOutside_AndNamesTheSession()
    {
        var session = Guid.NewGuid();
        var finished = new List<int>();
        var run = Render<CardRun>(parameters => parameters
            .Add(p => p.Round, [First])
            .Add(p => p.Documents, new DocumentLookup(Services.GetRequiredService<ILearningMaterial>()))
            .Add(p => p.Sections, new SectionLookup(directory))
            .Add(p => p.SessionId, session)
            .Add(p => p.OnFinished, finished.Add));

        run.Find(".card-reveal").Click();
        run.Find("[data-rating=Good]").Click();

        Assert.Equal(session, Assert.Single(cards.Reviewed).SessionId);
        Assert.Equal([1], finished);
        Assert.Empty(cards.Listed);
    }

    private IRenderedComponent<LearnCards> Open(Guid? topic = null)
    {
        SetRendererInfo(new RendererInfo("WebAssembly", isInteractive: true));
        return Render<LearnCards>(parameters => parameters.Add(p => p.TopicId, topic));
    }

    private static IEnumerable<(string, string?)> Ways(IRenderedComponent<LearnCards> page) =>
        page.FindAll(".cards-done a").Select(link => (link.TextContent, link.GetAttribute("href")));

    private static void Rate(IRenderedComponent<LearnCards> page, string rating)
    {
        page.Find(".card-reveal").Click();
        page.Find($"[data-rating={rating}]").Click();
    }

    private static void Report(IRenderedComponent<LearnCards> page)
    {
        page.Find(".report-open").Click();
        page.Find("[data-report=wrong]").Click();
    }

    private static CardInfo Card(string front, string back) =>
        new(Guid.NewGuid(), Topic, CardText.Markdown(front), CardText.Markdown(back), CardOrigins.Generated);

    private string Focused() => Assert.IsType<ElementReference>(FocusCalls().Last().Arguments[0]).Id;

    private IEnumerable<JSRuntimeInvocation> FocusCalls() =>
        JSInterop.Invocations.Where(invocation => invocation.Identifier.EndsWith("focus", StringComparison.Ordinal));

    private static string ReferenceId(AngleSharp.Dom.IElement element) => element.Attributes
        .Single(attribute => attribute.Name.Equals("blazor:elementReference", StringComparison.OrdinalIgnoreCase)).Value;
}