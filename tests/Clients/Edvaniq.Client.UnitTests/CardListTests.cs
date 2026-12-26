using AngleSharp.Dom;

using Bunit;

using Edvaniq.Client.Core;
using Edvaniq.Client.UI.Feedback;
using Edvaniq.Client.UI.Pages;
using Edvaniq.Client.UI.Shell;

using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Client.UnitTests;

// #434: the cards by topic, with filters, paging and a word for every empty or failed state
public sealed class CardListTests : BunitContext
{
    private const string TraceId = "4bf92f3577b34da6a3ce929d0e0e4736";

    private static readonly Guid Photosynthese = Guid.Parse("5f0c4a3e-1b2d-4c5e-8f9a-0b1c2d3e4f50");
    private static readonly Guid Lichtreaktion = Guid.Parse("6a1b2c3d-4e5f-4a6b-8c7d-9e0f1a2b3c4d");
    private static readonly Guid Zellatmung = Guid.Parse("8c3d4e5f-6a7b-4c8d-9e0f-1a2b3c4d5e6f");
    private static readonly Guid Vererbung = Guid.Parse("9d4e5f6a-7b8c-4d9e-0f1a-2b3c4d5e6f7a");
    private static readonly LearningGoalInfo Biologie = Goal("Biologie");
    private static readonly LearningGoalInfo Genetik = Goal("Genetik");

    private readonly FakeCards cards = new();
    private readonly FakeCardRequests requests = new();
    private readonly FakeTopicDirectory directory = new()
    {
        Topics = CallOutcome<IReadOnlyList<TopicInfo>>.Ok(
        [
            new(Photosynthese, "Photosynthese", [new(Lichtreaktion, "Lichtreaktion")], LearningGoalId: Biologie.Id),
            new(Zellatmung, "Zellatmung", [], LearningGoalId: Biologie.Id),
            new(Vererbung, "Vererbung", [], LearningGoalId: Genetik.Id),
        ]),
    };
    private readonly FakeLearningGoals goals = new();

    private static TimeSpan Wait => TimeSpan.FromSeconds(10);

    public CardListTests()
    {
        Services.AddSingleton<ICards>(cards);
        Services.AddSingleton<ICardRequests>(requests);
        Services.AddSingleton(new SummaryPolling(TimeSpan.FromMilliseconds(10), TimeSpan.FromSeconds(10)));
        Services.AddSingleton<ITopicDirectory>(directory);
        Services.AddSingleton<ILearningGoals>(goals);
        Services.AddSingleton<ILearningMaterial>(new FakeLearningMaterial());
        Services.AddSingleton<ISources>(new FakeSources());
        JSInterop.Mode = JSRuntimeMode.Loose;
        SetRendererInfo(new RendererInfo("WebAssembly", isInteractive: true));
    }

    private NavigationManager Navigation => Services.GetRequiredService<NavigationManager>();

    [Fact]
    public void Topics_ShowTheirCounts_AndLoadCardsOnlyWhenOpened()
    {
        cards.Counts(new(Photosynthese, 12, 2, 1), new(Lichtreaktion, 1, 0, 0)).Page(null, Generated("Was entsteht?"));

        var page = Open();

        Assert.Equal("Karten", page.Find("h1").TextContent);
        Assert.Equal("Karten lernen", page.Find("a[href='karten/lernen']").TextContent);
        Assert.Equal(["Photosynthese", "Lichtreaktion"], GroupNames(page));
        Assert.Equal(["12 Karten, 2 ausgesetzt", "1 Karte"], page.FindAll(".card-group-count").Select(count => count.TextContent));
        Assert.Equal(("H2", "H3"), (Toggle(page, "Photosynthese").ParentElement!.TagName, Toggle(page, "Lichtreaktion").ParentElement!.TagName));
        Assert.Empty(cards.PagesAsked);

        Toggle(page, "Photosynthese").Click();
        Toggle(page, "Photosynthese").Click();
        Toggle(page, "Photosynthese").Click();

        Assert.Equal([(Photosynthese, null, null)], cards.PagesAsked);
        Assert.Equal("true", Toggle(page, "Photosynthese").GetAttribute("aria-expanded"));
        Assert.Equal("Was entsteht?", page.Find("h3.card-front").TextContent.Trim());
    }

    // The front alone must not give the answer away
    [Fact]
    public void Card_ShowsItsAnswerOnlyWhenOpened()
    {
        var card = Generated("Was entsteht?") with { Explanation = CardText.Markdown("Wasser wird gespalten.") };
        cards.Counts(new TopicCardCount(Photosynthese, 1, 0, 0)).Page(null, card);
        var page = Open("?thema=" + Photosynthese);

        Assert.DoesNotContain("Sauerstoff", page.Markup);
        Assert.DoesNotContain("Wasser wird", page.Markup);

        CardToggle(page).Click();

        Assert.Equal(["Antwort", "Erklärung"], page.FindAll("h4.card-part").Select(heading => heading.TextContent));
        Assert.Contains("Sauerstoff", page.Find(".card-answer").TextContent);
    }

    public static TheoryData<string, bool, bool, string> Facts => new()
    {
        { CardOrigins.Generated, false, false, "Aktiv" },
        { CardOrigins.Generated, true, true, "Ausgesetzt, Von dir geändert" },
        { CardOrigins.Mistake, false, false, "Aktiv, Aus einer Frage" },
        { CardOrigins.Mistake, false, true, "Aktiv, Aus einer Frage, Von dir geändert" },
        { CardOrigins.Own, true, true, "Ausgesetzt, Eigene Karte" },
    };

    [Theory]
    [MemberData(nameof(Facts))]
    public void Card_SaysItsStateAndOrigin(string origin, bool suspended, bool changed, string facts)
    {
        cards.Counts(new TopicCardCount(Photosynthese, 1, 0, 0)).Page(null, Generated("Frage") with { Origin = origin, Suspended = suspended, TextChanged = changed });

        var page = Open("?thema=" + Photosynthese);

        Assert.Equal(facts, page.Find(".card-facts").TextContent);
        Assert.Equal(origin == CardOrigins.Own ? 0 : 1, page.FindAll(".ai-label").Count);
        Assert.Equal(origin == CardOrigins.Own ? 0 : 1, page.FindAll(".card-front-text[data-ai-generated=true]").Count);
    }

    // Cards whose topic is gone must not look like no cards at all
    [Fact]
    public void OnlyCardsOfTopicsThatAreGone_ShowNoGroup()
    {
        cards.Counts(new TopicCardCount(Guid.NewGuid(), 4, 0, 0));

        var page = Open();

        Assert.Empty(page.FindAll(".card-group"));
        Assert.Equal("Zu deinen Themen gibt es gerade keine Karten.", EmptyTitle(page));
        Assert.Contains("Photosynthese (Biologie)", Options(page, "#card-picker-topic"));
    }

    [Fact]
    public void HiddenTopics_StandAtTheEnd_AndSaySo()
    {
        directory.Topics = CallOutcome<IReadOnlyList<TopicInfo>>.Ok(
        [
            new(Zellatmung, "Zellatmung", [], Hidden: true),
            new(Photosynthese, "Photosynthese", [new(Lichtreaktion, "Lichtreaktion", Hidden: true)]),
        ]);
        cards.Counts(new(Zellatmung, 1, 0, 0), new(Photosynthese, 1, 0, 0), new(Lichtreaktion, 1, 0, 0));

        var page = Open();

        Assert.Equal(["Photosynthese", "Zellatmung", "Lichtreaktion"], GroupNames(page));
        Assert.Equal(
            [
                "Dieses Thema ist ausgeblendet. Seine Karten pausieren, bis du es wieder einblendest.",
                "Unterthema von Photosynthese. Dieses Thema ist ausgeblendet. Seine Karten pausieren, bis du es wieder einblendest.",
            ],
            page.FindAll(".card-group-note").Select(note => note.TextContent));
    }

    [Fact]
    public void TopicWithoutOwnCards_IsOnlyTheHeadingOfItsSubtopics()
    {
        cards.Counts(new TopicCardCount(Lichtreaktion, 3, 0, 0));

        var page = Open();

        Assert.Equal("Photosynthese", page.Find("h2.card-group-heading").TextContent.Trim());
        Assert.Empty(page.FindAll("h2 button"));
        Assert.Equal(["3 Karten"], page.FindAll(".card-group-count").Select(count => count.TextContent));
    }

    [Fact]
    public void Paging_AddsTheNextCards_AndGivesTheFirstNewOneTheFocus()
    {
        var first = Generated("Eins");
        var second = Generated("Zwei");
        cards.Counts(new TopicCardCount(Photosynthese, 2, 0, 0)).Page("weiter", first).Page(null, first, second);
        var page = Open("?thema=" + Photosynthese);

        page.Find(".card-group-panel .state-actions button").Click();

        Assert.Equal(["Eins", "Zwei"], Fronts(page));
        Assert.Equal([(Photosynthese, null, null), (Photosynthese, null, "weiter")], cards.PagesAsked);
        Assert.Empty(page.FindAll(".card-group-panel .state-actions"));
        Assert.Equal(ReferenceId(page.FindAll(".card-front button")[1]), Focused());
    }

    // What is already there stays, only the missing page is asked again
    [Fact]
    public void PageThatFails_KeepsTheCards_AndCanBeTriedAgain()
    {
        cards.Counts(new TopicCardCount(Photosynthese, 2, 0, 0))
            .Page("weiter", Generated("Eins")).Page(CallOutcome<CardPage>.Failed(TraceId)).Page(null, Generated("Zwei"));
        var page = Open("?thema=" + Photosynthese);
        page.Find(".card-group-panel .state-actions button").Click();

        Assert.Equal(["Eins"], Fronts(page));
        Assert.Contains("Die Karten zu diesem Thema ließen sich gerade nicht laden.", page.Find(".card-group-panel [role=status]").TextContent);
        Assert.Contains(TraceId, page.Find(".card-group-panel").TextContent);
        Assert.Equal("Erneut versuchen", page.Find(".card-group-panel .state-actions button").TextContent);

        page.Find(".card-group-panel .state-actions button").Click();

        Assert.Equal(["Eins", "Zwei"], Fronts(page));
        Assert.Equal("weiter", cards.PagesAsked[^1].Cursor);
    }

    [Fact]
    public void Target_OpensItsTopic_AndLeavesTheAddress()
    {
        cards.Counts(new(Photosynthese, 1, 0, 0), new(Lichtreaktion, 1, 0, 0)).Page(null, Generated("Frage"));

        var page = Open("?thema=" + Lichtreaktion);

        Assert.Equal("true", Toggle(page, "Lichtreaktion").GetAttribute("aria-expanded"));
        Assert.Equal("false", Toggle(page, "Photosynthese").GetAttribute("aria-expanded"));
        Assert.Equal(ReferenceId(Toggle(page, "Lichtreaktion")), Focused());
        Assert.EndsWith("/karten", Navigation.Uri);
    }

    [Fact]
    public void TargetWithoutCards_IsNamed_AboveTheOtherTopics()
    {
        cards.Counts(new TopicCardCount(Photosynthese, 1, 0, 0));

        var page = Open("?thema=" + Zellatmung);

        Assert.EndsWith("/karten", Navigation.Uri);
        Assert.Equal("Zu „Zellatmung“ gibt es noch keine Karten.", EmptyTitle(page));
        Assert.Contains(FeedbackTexts.CardList.TopicEmptyHint, page.Find(".card-list-status").TextContent);
        var next = page.Find(".state-actions a");
        Assert.Equal(($"themen/{Zellatmung}/ueben", FeedbackTexts.LearnCards.Practice), (next.GetAttribute("href"), next.TextContent));
        Assert.Equal("Karten erstellen zu „Zellatmung“", ButtonText(page.Find(".card-request-button.button")));
        Assert.DoesNotContain("Zellatmung", Options(page, "#card-picker-topic"));
        Assert.Equal(["Photosynthese"], GroupNames(page));

        page.Find("#cards-goal").Change(Biologie.Id.ToString());
        Assert.Empty(page.FindAll(".empty-state"));
    }

    [Theory]
    [InlineData("nicht-gueltig")]
    [InlineData("11111111-2222-4333-8444-555555555555")]
    public void UnknownTarget_ShowsTheWholeList(string topic)
    {
        cards.Counts(new TopicCardCount(Photosynthese, 1, 0, 0));

        var page = Open("?thema=" + topic);

        Assert.Equal(["Photosynthese"], GroupNames(page));
        Assert.Empty(page.FindAll(".empty-state"));
    }

    [Fact]
    public void Filters_GoIntoTheAddress_AndNarrowTheList()
    {
        cards.Counts(new(Photosynthese, 5, 2, 3), new(Zellatmung, 1, 0, 0), new(Vererbung, 2, 0, 2)).Page(null, Generated("Frage") with { Origin = CardOrigins.Mistake });
        var page = Open();
        Assert.Equal(["Alle Lernziele", "Biologie", "Genetik"], Options(page, "#cards-goal"));
        Assert.Equal(["Alle Karten", "Aus Fragen gespeichert"], Options(page, "#cards-origin"));

        page.Find("#cards-goal").Change(Biologie.Id.ToString());
        Assert.EndsWith("/karten?lernziel=" + Biologie.Id, Navigation.Uri);
        Assert.Equal(["Photosynthese", "Zellatmung"], GroupNames(page));

        page.Find("#cards-origin").Change("fragen");
        Assert.EndsWith($"/karten?lernziel={Biologie.Id}&herkunft=fragen", Navigation.Uri);
        Assert.Equal(["Photosynthese"], GroupNames(page));
        Assert.Equal("3 Karten", page.Find(".card-group-count").TextContent);

        Toggle(page, "Photosynthese").Click();
        Assert.Equal([(Photosynthese, "mistake", null)], cards.PagesAsked);
    }

    [Fact]
    public void Filters_ComeBackWithTheAddress()
    {
        cards.Counts(new(Photosynthese, 5, 2, 3), new(Vererbung, 2, 0, 2));

        var page = Open($"?lernziel={Genetik.Id}&herkunft=fragen");

        Assert.Equal(["Vererbung"], GroupNames(page));
        Assert.Equal((Genetik.Id.ToString(), "fragen"), (Chosen(page, "#cards-goal"), Chosen(page, "#cards-origin")));
    }

    [Fact]
    public void WithoutAnyCard_ThePageSaysHowTheyComeAbout()
    {
        cards.Counts(new TopicCardCount(Photosynthese, 0, 0, 0));

        var page = Open();

        Assert.Equal("Du hast noch keine Karten.", EmptyTitle(page));
        Assert.Contains("Karten entstehen aus deinem Material.", page.Find(".empty-state").TextContent);
        Assert.Empty(page.FindAll(".state-actions a"));
        Assert.Equal(
            ["Bitte wählen", "Photosynthese (Biologie)", "Lichtreaktion (Unterthema von Photosynthese, Biologie)", "Zellatmung (Biologie)", "Vererbung (Genetik)"],
            Options(page, "select"));
        Assert.Empty(page.FindAll(".card-request"));
    }

    [Fact]
    public void WithoutAnyTopic_ThePageLeadsToTheTopics()
    {
        directory.Topics = CallOutcome<IReadOnlyList<TopicInfo>>.Ok([]);

        var page = Open();

        Assert.Equal("Du hast noch keine Karten.", EmptyTitle(page));
        Assert.Equal(("Zu den Themen", "themen"), (page.Find(".state-actions a").TextContent, page.Find(".state-actions a").GetAttribute("href")));
        Assert.Empty(page.FindAll("select"));
        Assert.Empty(page.FindAll(".card-request"));
    }

    // #558: without a goal the wizard comes first
    [Fact]
    public void WithoutAGoal_ThePageLeadsToTheWizard()
    {
        directory.Topics = CallOutcome<IReadOnlyList<TopicInfo>>.Ok([]);
        goals.List();

        var page = Open();

        Assert.Equal(FeedbackTexts.Plan.NoGoal, EmptyTitle(page));
        Assert.Contains(FeedbackTexts.GoalStart.NoGoalHint, page.Find(".empty-state").TextContent);
        Assert.Equal((FeedbackTexts.Plan.NoGoalLink, "lernziele/neu"), (page.Find(".state-actions a").TextContent, page.Find(".state-actions a").GetAttribute("href")));
    }

    [Fact]
    public void TopicWithoutCards_GetsSome_AndOpensWithThem()
    {
        requests.OnGet(new(CallResult.NotFound)).OnGet(FakeCardRequests.Ready(2));
        var first = new TopicCardCount(Photosynthese, 1, 0, 0);
        cards.Counts(first).Counts(first).Counts(first, new(Zellatmung, 2, 0, 0)).Page(null, Generated("Neu?"), Generated("Auch neu?"));
        var page = Open();
        page.Find("#card-picker-topic").Change(Zellatmung.ToString());

        page.Find(".card-request-button").Click();

        page.WaitForAssertion(() => Assert.Equal(["Neu?", "Auch neu?"], Fronts(page)), Wait);
        Assert.Equal([Zellatmung], requests.Requested);
        Assert.Equal("true", Toggle(page, "Zellatmung").GetAttribute("aria-expanded"));
        Assert.DoesNotContain(Options(page, "#card-picker-topic"), text => text.StartsWith("Zellatmung", StringComparison.Ordinal));
        SpinWait.SpinUntil(() => JSInterop.Invocations.Any(call => call.Identifier.EndsWith(".focus", StringComparison.Ordinal)), Wait);
        JSInterop.VerifyFocusAsyncInvoke();
    }

    [Fact]
    public void OpenTopic_ListsItsNewCards_AndSaysHowMany()
    {
        requests.OnGet(new(CallResult.NotFound)).OnGet(FakeCardRequests.Ready(1));
        var before = new TopicCardCount(Photosynthese, 1, 0, 0);
        cards.Counts(before).Counts(before).Counts(new TopicCardCount(Photosynthese, 2, 0, 0)).Page(null, Generated("Alt?")).Page(null, Generated("Neu?"), Generated("Alt?"));
        var page = Open("?thema=" + Photosynthese);

        page.Find(".card-group-panel .card-request-button").Click();

        page.WaitForAssertion(() => Assert.Equal(["Neu?", "Alt?"], Fronts(page)), Wait);
        Assert.Equal("2 Karten", page.Find(".card-group-count").TextContent);
        Assert.Contains("1 neue Karte ist da.", page.Find(".card-group-panel .card-request-status").TextContent);
        Assert.Equal((Photosynthese, null, null), cards.PagesAsked[^1]);
    }

    // The filter would hide the new cards at once
    [Fact]
    public void OnlyFromQuestions_OffersNoNewCards()
    {
        cards.Counts(new TopicCardCount(Photosynthese, 1, 0, 1)).Page(null, Generated("Frage") with { Origin = CardOrigins.Mistake });

        var page = Open($"?thema={Photosynthese}&herkunft=fragen");

        Assert.Equal(["Frage"], Fronts(page));
        Assert.Empty(page.FindAll(".card-request, .card-picker"));
    }

    [Fact]
    public void GoalWithoutCards_LeadsToItsMaterial()
    {
        cards.Counts(new TopicCardCount(Photosynthese, 1, 0, 0));

        var page = Open("?lernziel=" + Genetik.Id);

        Assert.Equal("Zu diesem Lernziel gibt es noch keine Karten.", EmptyTitle(page));
        Assert.Equal(Topics.LinkTo(Genetik.Id), page.Find(".state-actions a").GetAttribute("href"));
        Assert.NotNull(page.Find("#cards-goal"));
    }

    [Fact]
    public void NoCardsFromQuestions_LeadsBackToAll()
    {
        cards.Counts(new TopicCardCount(Photosynthese, 1, 0, 0));
        var page = Open("?herkunft=fragen");
        Assert.Equal("Hier gibt es keine Karten, die du aus Fragen gespeichert hast.", EmptyTitle(page));

        page.Find(".state-actions button").Click();

        Assert.EndsWith("/karten", Navigation.Uri);
        Assert.Equal(["Photosynthese"], GroupNames(page));
    }

    [Theory]
    [InlineData("counts")]
    [InlineData("topics")]
    public void AnyPartThatFails_SaysSo_AndCanBeTriedAgain(string part)
    {
        var topics = directory.Topics;
        if (part == "counts")
        {
            cards.Counts(CallOutcome<IReadOnlyList<TopicCardCount>>.Failed(TraceId));
        }

        cards.Counts(new TopicCardCount(Photosynthese, 1, 0, 0));
        directory.Topics = part == "topics" ? CallOutcome<IReadOnlyList<TopicInfo>>.Failed(TraceId) : topics;

        goals.List(Biologie);
        var page = Open();
        Assert.Contains("Deine Karten ließen sich gerade nicht laden.", page.Find(".card-list-status").TextContent);
        Assert.Contains(TraceId, page.Find(".card-list-status").TextContent);
        Assert.Empty(page.FindAll(".empty-state"));

        directory.Topics = topics;
        page.Find(".state-actions button").Click();

        Assert.Equal(["Photosynthese"], GroupNames(page));
        Assert.Empty(page.FindAll(".state-actions"));
    }

    // #1318: cards of a completed goal take no space until the user asks for them
    [Fact]
    public void CompletedGoal_IsHidden_UntilTheSwitchShowsIt()
    {
        goals.List(Biologie, Completed(Genetik));
        cards.Counts(new(Photosynthese, 1, 0, 0), new(Vererbung, 2, 0, 0));
        var page = Open();
        Assert.Equal(["Photosynthese"], GroupNames(page));
        Assert.Empty(page.FindAll("#cards-goal"));
        Assert.DoesNotContain(Options(page, ".card-picker"), option => option.Contains("Vererbung", StringComparison.Ordinal));
        var shown = page.Find("#cards-completed");
        Assert.Equal(("switch", false), (shown.GetAttribute("role"), shown.HasAttribute("checked")));
        Assert.Equal("Karten beendeter Lernziele anzeigen", page.Find("label[for=cards-completed]").TextContent);

        shown.Change(true);

        Assert.EndsWith("/karten?beendete=ja", Navigation.Uri);
        Assert.Equal(["Photosynthese", "Vererbung"], GroupNames(page));
        Assert.Equal(["Alle Lernziele", "Biologie", "Genetik"], Options(page, "#cards-goal"));
        Assert.True(page.Find("#cards-completed").HasAttribute("checked"));

        page.Find("#cards-completed").Change(false);

        Assert.EndsWith("/karten", Navigation.Uri);
        Assert.Equal(["Photosynthese"], GroupNames(page));
    }

    [Fact]
    public void Switch_StaysOn_WhileOtherFiltersChange()
    {
        goals.List(Biologie, Completed(Genetik));
        cards.Counts(new(Photosynthese, 1, 0, 1), new(Vererbung, 2, 0, 2));
        var page = Open("?beendete=ja");

        page.Find("#cards-goal").Change(Genetik.Id.ToString());
        page.Find("#cards-origin").Change("fragen");

        Assert.EndsWith($"/karten?lernziel={Genetik.Id}&herkunft=fragen&beendete=ja", Navigation.Uri);
        Assert.Equal(["Vererbung"], GroupNames(page));

        page.Find("#cards-completed").Change(false);

        Assert.EndsWith("/karten?herkunft=fragen", Navigation.Uri);
        Assert.Equal(["Photosynthese"], GroupNames(page));
    }

    // An exam that is over is no decision yet, and a goal that runs again brings its cards back
    [Theory]
    [InlineData(LearningGoalValues.Active)]
    [InlineData(LearningGoalValues.NeedsDecision)]
    public void GoalThatIsNotCompleted_KeepsItsCardsInSight(string status)
    {
        goals.List(Biologie, Completed(Genetik)).List(Biologie, Genetik with { Status = status });
        cards.Counts(new(Photosynthese, 1, 0, 0), new(Vererbung, 2, 0, 0));
        Assert.Equal(["Photosynthese"], GroupNames(Open()));

        var page = Open();

        Assert.Equal(["Photosynthese", "Vererbung"], GroupNames(page));
        Assert.Empty(page.FindAll("#cards-completed"));
    }

    [Fact]
    public void LinkToACompletedTopic_OpensIt()
    {
        goals.List(Biologie, Completed(Genetik));
        cards.Counts(new(Photosynthese, 1, 0, 0), new(Vererbung, 1, 0, 0)).Page(null, Generated("Frage"));

        var page = Open("?thema=" + Vererbung);

        Assert.Equal(["Frage"], Fronts(page));
        Assert.True(page.Find("#cards-completed").HasAttribute("checked"));
        Assert.EndsWith("/karten?beendete=ja", Navigation.Uri);
    }

    [Fact]
    public void LinkToACompletedGoal_ShowsIt()
    {
        goals.List(Biologie, Completed(Genetik));
        cards.Counts(new(Photosynthese, 1, 0, 0), new(Vererbung, 1, 0, 0));
        var page = Open("?lernziel=" + Genetik.Id);
        Assert.Equal(["Vererbung"], GroupNames(page));
        Assert.True(page.Find("#cards-completed").HasAttribute("checked"));

        page.Find("#cards-completed").Change(false);

        Assert.Equal(["Photosynthese"], GroupNames(page));
    }

    [Fact]
    public void OnlyCompletedGoals_SaysWhereTheCardsAre()
    {
        goals.List(Biologie, Completed(Genetik));
        cards.Counts(new TopicCardCount(Vererbung, 1, 0, 0));

        var page = Open();

        Assert.Equal("Zu deinen laufenden Lernzielen gibt es gerade keine Karten.", EmptyTitle(page));
        Assert.Contains("Du kannst sie oben einblenden.", page.Find(".empty-state").TextContent);
        page.Find("#cards-completed").Change(true);
        Assert.Equal(["Vererbung"], GroupNames(page));
        Assert.Empty(page.FindAll(".empty-state"));
    }

    [Fact]
    public void CardsWithoutTopic_StayInSight_NextToHiddenOnes()
    {
        goals.List(Biologie, Completed(Genetik));
        cards.Counts(new TopicCardCount(Vererbung, 1, 0, 0));
        cards.WithoutTopic(Generated("Frage") with { Origin = CardOrigins.Own });

        var page = Open();

        Assert.NotEmpty(page.FindAll(".loose-cards"));
        Assert.Empty(page.FindAll(".empty-state"));
        Assert.NotEmpty(page.FindAll("#cards-completed"));
    }

    // Nothing is hidden on a guess
    [Theory]
    [InlineData("")]
    [InlineData("?beendete=ja")]
    public void GoalsThatFail_LeaveAllCardsInSight(string query)
    {
        goals.List(CallOutcome<IReadOnlyList<LearningGoalInfo>>.Failed(TraceId));
        cards.Counts(new(Photosynthese, 1, 0, 0), new(Vererbung, 2, 0, 0));

        var page = Open(query);

        Assert.Equal(["Photosynthese", "Vererbung"], GroupNames(page));
        Assert.Empty(page.FindAll("#cards-completed, #cards-goal, .empty-state"));
    }

    [Fact]
    public void SignedOut_LeavesTheWordToTheShell()
    {
        cards.Counts(CallOutcome<IReadOnlyList<TopicCardCount>>.SignedOut);

        var page = Open();

        Assert.Equal("", page.Find(".card-list-status").TextContent.Trim());
        Assert.Empty(page.FindAll(".state-actions"));
    }

    [Theory]
    [InlineData(CardOrigins.Generated, false, true)]
    [InlineData(CardOrigins.Mistake, false, true)]
    [InlineData(CardOrigins.Own, false, false)]
    [InlineData(CardOrigins.Generated, true, false)]
    public void OpenCard_CanBeReported_UnlessTheUserWroteIt(string origin, bool changed, bool offered)
    {
        cards.Counts(new TopicCardCount(Photosynthese, 1, 0, 0)).Page(null, Generated("Frage") with { Origin = origin, TextChanged = changed });
        var page = Open("?thema=" + Photosynthese);
        Assert.Empty(page.FindAll(".report-open"));

        CardToggle(page).Click();

        Assert.Equal(offered ? 1 : 0, page.FindAll(".report-open").Count);
    }

    [Fact]
    public void ReportedCard_LeavesANote_AndTakesItsOtherDirectionAlong()
    {
        var pair = Guid.NewGuid();
        var card = Generated("Hin") with { PairId = pair };
        cards.Counts(new TopicCardCount(Photosynthese, 3, 0, 0)).Counts(new TopicCardCount(Photosynthese, 1, 0, 0))
            .Page(null, card, Generated("Zurück") with { PairId = pair }, Generated("Andere"));
        var page = Open("?thema=" + Photosynthese);
        CardToggle(page).Click();
        page.Find(".report-open").Click();
        Assert.Contains("auch die Gegenrichtung", page.Find(".report").TextContent);

        page.Find("[data-report=wrong]").Click();

        Assert.Equal([(card.Id, ReportReason.Wrong)], cards.Flagged);
        Assert.Equal("Du hast diese Karte gemeldet.", page.Find(".card-gone").TextContent);
        Assert.Contains("Für deinen Lernstand zählt sie nicht.", page.Find(".card-entry").TextContent);
        Assert.Equal(ReferenceId(page.Find(".card-gone span")), Focused());
        Assert.Equal(["Andere"], Fronts(page));
        Assert.Equal("1 Karte", page.Find(".card-group-count").TextContent);
    }

    // Its note would go with the group otherwise
    [Fact]
    public void LastCardReported_KeepsItsTopicUntilTheFilterChanges()
    {
        cards.Counts(new(Photosynthese, 1, 0, 0), new(Vererbung, 1, 0, 0)).Counts(new TopicCardCount(Vererbung, 1, 0, 0)).Page(null, Generated("Frage"));
        var page = Open("?thema=" + Photosynthese);
        CardToggle(page).Click();
        page.Find(".report-open").Click();

        page.Find("[data-report=none]").Click();

        Assert.Equal(["Photosynthese", "Vererbung"], GroupNames(page));
        Assert.Equal("Du hast diese Karte gemeldet.", page.Find(".card-gone").TextContent);

        page.Find("#cards-goal").Change(Genetik.Id.ToString());
        page.Find("#cards-goal").Change("");
        Assert.Equal(["Vererbung"], GroupNames(page));
    }

    [Fact]
    public void CardThatIsGone_SaysSo()
    {
        cards.FlagResult = CallResult.NotFound;
        cards.Counts(new TopicCardCount(Photosynthese, 1, 0, 0)).Page(null, Generated("Frage"));
        var page = Open("?thema=" + Photosynthese);
        CardToggle(page).Click();
        page.Find(".report-open").Click();

        page.Find("[data-report=none]").Click();

        Assert.Equal("Diese Karte gibt es nicht mehr.", page.Find(".card-entry").TextContent.Trim());
    }

    [Fact]
    public void Prerendering_AsksForNothing()
    {
        SetRendererInfo(new RendererInfo("Static", isInteractive: false));

        Open();

        Assert.Empty(cards.PagesAsked);
        Assert.Equal((0, 0), (directory.TopicCalls, goals.ListCalls));
    }

    [Fact]
    public void Link_NamesTheTopic_AndOpensIt()
    {
        var link = Render<CardsLink>(parameters => parameters.Add(view => view.TopicId, Photosynthese).Add(view => view.Name, "Photosynthese")).Find("a");

        Assert.Equal(("Karten ansehen zu „Photosynthese“", "karten?thema=" + Photosynthese), (link.TextContent, link.GetAttribute("href")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void HiddenTopicWithoutCards_OffersNoPracticeAndNoCardForIt(bool withItsTopic)
    {
        directory.Topics = CallOutcome<IReadOnlyList<TopicInfo>>.Ok(
        [
            new(Photosynthese, "Photosynthese", []),
            new(Zellatmung, "Zellatmung", [new(Lichtreaktion, "Lichtreaktion", Hidden: !withItsTopic)], Hidden: withItsTopic),
        ]);
        cards.Counts(new TopicCardCount(Photosynthese, 1, 0, 0));

        var page = Open("?thema=" + Lichtreaktion);

        Assert.Equal("Zu „Lichtreaktion“ gibt es noch keine Karten.", EmptyTitle(page));
        Assert.Contains(FeedbackTexts.TopicDirectory.HiddenPauses, page.Find(".card-list-status").TextContent);
        Assert.Empty(page.FindAll(".state-actions"));
        Assert.Equal(withItsTopic ? [] : ["Zellatmung"], page.FindAll(".card-picker option").Select(option => option.TextContent.Trim()).Skip(1));
        Assert.Equal("karten/neu", page.Find(".new-card-link").GetAttribute("href"));
    }

    private IRenderedComponent<CardList> Open(string query = "")
    {
        if (!goals.HasLists)
        {
            goals.List(Biologie, Genetik);
        }

        Navigation.NavigateTo("karten" + query);
        return Render<CardList>();
    }

    private static string ButtonText(IElement button) => string.Join(' ', button.TextContent.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static List<string> GroupNames(IRenderedComponent<CardList> page) =>
        [.. page.FindAll(".card-group-heading").Select(heading => heading.TextContent.Trim())];

    private static List<string> Fronts(IRenderedComponent<CardList> page) =>
        [.. page.FindAll(".card-front").Select(front => front.TextContent.Trim())];

    private static List<string> Options(IRenderedComponent<CardList> page, string select) =>
        [.. page.FindAll(select + " option").Select(option => option.TextContent.Trim())];

    private static string? Chosen(IRenderedComponent<CardList> page, string select) => page.Find(select).GetAttribute("value");

    private static string EmptyTitle(IRenderedComponent<CardList> page) => page.Find(".empty-state p, .empty-state h2").TextContent;

    private static IElement Toggle(IRenderedComponent<CardList> page, string name) =>
        page.FindAll(".card-group-heading button").Single(button => button.TextContent.Trim() == name);

    private static IElement CardToggle(IRenderedComponent<CardList> page) => page.Find(".card-front button");

    private static string? ReferenceId(IElement element) =>
        element.Attributes.Single(attribute => attribute.Name.StartsWith("blazor:elementreference", StringComparison.OrdinalIgnoreCase)).Value;

    private string? Focused() =>
        JSInterop.Invocations["Blazor._internal.domWrapper.focus"][^1].Arguments[0] is ElementReference reference ? reference.Id : null;

    private static CardInfo Generated(string front) =>
        new(Guid.NewGuid(), Photosynthese, CardText.Markdown(front), CardText.Markdown("Sauerstoff"), CardOrigins.Generated);

    private static LearningGoalInfo Completed(LearningGoalInfo goal) => goal with { Status = LearningGoalValues.Completed };

    private static LearningGoalInfo Goal(string name) =>
        new(Guid.NewGuid(), LearningGoalValues.FreeLearning, name, null, null, null, "de", null, DateTime.UnixEpoch);
}