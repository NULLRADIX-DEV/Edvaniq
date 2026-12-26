using AngleSharp.Dom;

using Bunit;

using Edvaniq.Client.Core;
using Edvaniq.Client.UI.Pages;

using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Client.UnitTests;

// #1218: cards whose topic is gone stand above the topics until they get a new one
public sealed class LooseCardsTests : BunitContext
{
    private const string TraceId = "4bf92f3577b34da6a3ce929d0e0e4736";

    private static readonly Guid Photosynthese = Guid.NewGuid();
    private static readonly Guid Lichtreaktion = Guid.NewGuid();
    private static readonly Guid Vererbung = Guid.NewGuid();
    private static readonly Guid Gone = Guid.NewGuid();
    private static readonly LearningGoalInfo Biologie = Goal("Biologie");
    private static readonly LearningGoalInfo Genetik = Goal("Genetik");

    private readonly FakeCards cards = new();
    private readonly FakeTopicDirectory directory = new()
    {
        Topics = CallOutcome<IReadOnlyList<TopicInfo>>.Ok(
        [
            new(Photosynthese, "Photosynthese", [new(Lichtreaktion, "Lichtreaktion"), new(Guid.NewGuid(), "Versteckt", Hidden: true)], LearningGoalId: Biologie.Id),
            new(Vererbung, "Vererbung", [], LearningGoalId: Genetik.Id),
            new(Guid.NewGuid(), "Ausgeblendet", [new(Guid.NewGuid(), "Darunter")], Hidden: true, LearningGoalId: Biologie.Id),
        ]),
    };
    private readonly FakeLearningGoals goals = new();

    public LooseCardsTests()
    {
        Services.AddSingleton<ICards>(cards);
        Services.AddSingleton<ICardRequests>(new FakeCardRequests());
        Services.AddSingleton<ITopicDirectory>(directory);
        Services.AddSingleton<ILearningGoals>(goals);
        Services.AddSingleton<ILearningMaterial>(new FakeLearningMaterial());
        Services.AddSingleton<ISources>(new FakeSources());
        JSInterop.Mode = JSRuntimeMode.Loose;
        SetRendererInfo(new RendererInfo("WebAssembly", isInteractive: true));
    }

    [Fact]
    public void Group_StandsAboveTheTopics_AndSaysThatItsCardsPause()
    {
        cards.Counts(new(Photosynthese, 1, 0, 0), new(Gone, 2, 0, 0)).WithoutTopic(Own("Eins"), Own("Zwei"));

        var page = Open();

        Assert.Equal(["Karten ohne Thema", "Photosynthese", "Themen ohne Karten"], page.FindAll("h2").Select(heading => heading.TextContent.Trim()));
        Assert.Equal("2 Karten", page.Find(".loose-cards-count").TextContent);
        Assert.Contains("Diese Karten pausieren, bis du ihnen ein Thema gibst.", page.Find(".loose-cards").TextContent);
        Assert.Equal("false", Toggle(page).GetAttribute("aria-expanded"));

        Toggle(page).Click();

        Assert.False(page.Find($"#{Toggle(page).GetAttribute("aria-controls")}").HasAttribute("hidden"));
        Assert.Equal(["Eins", "Zwei"], Fronts(page));
    }

    [Fact]
    public void WithoutSuchCards_ThereIsNoGroup()
    {
        cards.Counts(new TopicCardCount(Photosynthese, 1, 0, 0));

        Assert.Empty(Open().FindAll(".loose-cards"));
    }

    [Fact]
    public void OnlySuchCards_NeedNoWordAboutTheTopics()
    {
        cards.Counts(new TopicCardCount(Gone, 1, 0, 0)).WithoutTopic(Own("Eins"));

        var page = Open();

        Assert.NotNull(page.Find(".loose-cards"));
        Assert.Empty(page.FindAll(".empty-state"));
    }

    // They have no goal and never come from a question
    [Theory]
    [InlineData("?herkunft=fragen")]
    [InlineData("?lernziel=")]
    public void Filter_LeavesThemOut(string query)
    {
        cards.Counts(new(Photosynthese, 1, 0, 1), new(Gone, 1, 0, 0)).WithoutTopic(Own("Eins"));

        var page = Open(query.EndsWith('=') ? query + Biologie.Id : query);

        Assert.Empty(page.FindAll(".loose-cards"));
        Assert.Single(page.FindAll(".card-group"));
    }

    [Fact]
    public void Choice_HasOnlyShownTopics_AndTellsThemApart()
    {
        cards.Counts(new TopicCardCount(Gone, 1, 0, 0)).WithoutTopic(Own("Eins"));

        var page = Open();

        Assert.Equal(
            ["Bitte wählen", "Photosynthese (Biologie)", "Lichtreaktion (Unterthema von Photosynthese, Biologie)", "Vererbung (Genetik)"],
            page.FindAll(".assign-topic option").Select(option => option.TextContent.Trim()));
    }

    // Flashcards moves every card, also those the page doesn't show
    [Fact]
    public void MoreCardsThanShown_TheButtonNamesThemAll()
    {
        cards.Counts(new TopicCardCount(Gone, 240, 0, 0)).WithoutTopic(240, Own("Eins"), Own("Zwei"));

        var page = Open();

        Assert.Equal("Alle 240 Karten zuordnen", AssignAll(page).QuerySelector("button")!.TextContent);
        Assert.Equal("Hier stehen die ältesten 2 von 240 Karten.", page.Find(".loose-cards-oldest").TextContent);
    }

    [Fact]
    public void AssignAll_MovesThem_AndTheirTopicShowsThem()
    {
        cards.Counts(new TopicCardCount(Gone, 2, 0, 0)).Counts(new TopicCardCount(Vererbung, 2, 0, 0))
            .WithoutTopic(Own("Eins"), Own("Zwei")).WithoutTopic()
            .Move(CallOutcome<MovedCards>.Ok(new MovedCards(2)));
        var page = Open();

        Assign(page, AssignAll(page), Vererbung);

        Assert.Equal([(null, Vererbung)], cards.Moved);
        Assert.Equal("2 Karten gehören jetzt zu „Vererbung“.", Done(page).TextContent);
        Assert.Equal(ReferenceId(Done(page)), Focused());
        Assert.Empty(page.FindAll(".loose-cards"));
        Assert.Equal("Vererbung", page.Find(".card-group-heading").TextContent.Trim());
    }

    [Fact]
    public void OneCard_MovesAlone_AndItsOpenTopicLoadsAgain()
    {
        var moving = Own("Eins");
        cards.Counts(new(Photosynthese, 1, 0, 0), new(Gone, 2, 0, 0)).Counts(new(Photosynthese, 2, 0, 0), new(Gone, 1, 0, 0))
            .WithoutTopic(moving, Own("Zwei")).WithoutTopic(Own("Zwei"))
            .Page(null, Own("Alt")).Page(null, Own("Alt"), moving);
        var page = Open("?thema=" + Photosynthese);
        page.Find(".loose-cards .card-front button").Click();
        Assert.Equal("Zuordnen: Eins", page.Find(".card-panel .assign-topic button").GetAttribute("aria-label"));
        Assert.False(AssignAll(page).QuerySelector("button")!.HasAttribute("aria-label"));

        Assign(page, page.Find(".card-panel .assign-topic"), Photosynthese);

        Assert.Equal([(moving, Photosynthese)], cards.Moved);
        Assert.Equal("1 Karte gehört jetzt zu „Photosynthese“.", Done(page).TextContent);
        Assert.Equal(["Zwei"], page.FindAll(".loose-cards .card-front").Select(front => front.TextContent.Trim()));
        Assert.Equal("2 Karten", page.Find(".card-group-count").TextContent);

        page.Find(".card-group-heading button").Click();
        Assert.Equal(["Alt", "Eins"], page.FindAll(".card-group .card-front").Select(front => front.TextContent.Trim()));
    }

    [Fact]
    public void WithoutAChoice_NothingIsSent()
    {
        cards.Counts(new TopicCardCount(Gone, 1, 0, 0)).WithoutTopic(Own("Eins"));
        var page = Open();
        Assert.Equal(("Thema für diese Karte (Pflichtfeld)", "Zuordnen"), (AssignAll(page).QuerySelector("label")!.TextContent, AssignAll(page).QuerySelector("button")!.TextContent));
        var choice = ReferenceId(page.Find(".assign-topic select"));

        AssignAll(page).Submit();

        Assert.Empty(cards.Moved);
        Assert.EndsWith("Wähl zuerst ein Thema.", page.Find(".field-error").TextContent);
        Assert.Equal(choice, Focused());
    }

    [Theory]
    [InlineData(TopicRefusal.TopicGone, "Dieses Thema gibt es nicht mehr. Wähl ein anderes.")]
    [InlineData(TopicRefusal.TopicHidden, "Dieses Thema ist ausgeblendet. Wähl ein anderes oder blende es zuerst ein.")]
    public void RefusedTopic_SaysWhy_AndAnotherOneWorks(TopicRefusal refusal, string text)
    {
        cards.Counts(new TopicCardCount(Gone, 1, 0, 0)).WithoutTopic(Own("Eins"))
            .Move(new CallOutcome<MovedCards>(CallResult.Rejected, new MovedCards(Refusal: refusal)));
        var page = Open();
        Assign(page, AssignAll(page), Vererbung);
        Assert.EndsWith(text, page.Find(".field-error").TextContent);

        Assign(page, AssignAll(page), Photosynthese);

        Assert.Equal("1 Karte gehört jetzt zu „Photosynthese“.", Done(page).TextContent);
    }

    // Only a refusal before saving can promise that nothing changed
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Failure_PromisesOnlyWhatIsKnown_AndCanBeRepeated(bool answered)
    {
        cards.Counts(new TopicCardCount(Gone, 1, 0, 0)).WithoutTopic(Own("Eins"))
            .Move(new CallOutcome<MovedCards>(CallResult.Failed, answered ? new MovedCards(Refusal: TopicRefusal.Unavailable) : null, TraceId));
        var page = Open();
        Assign(page, AssignAll(page), Vererbung);

        var status = page.Find(".assign-topic [role=status]").TextContent;
        Assert.Contains("Das Zuordnen hat nicht geklappt.", status);
        Assert.Contains(TraceId, status);
        Assert.Equal(answered, status.Contains("Es hat sich nichts geändert.", StringComparison.Ordinal));
        Assert.Equal(!answered, status.Contains("dabei kann nichts doppelt passieren", StringComparison.Ordinal));

        AssignAll(page).Submit();

        Assert.Equal(2, cards.Moved.Count);
        Assert.Equal("1 Karte gehört jetzt zu „Vererbung“.", Done(page).TextContent);
    }

    // The first try got through, only its answer was lost
    [Fact]
    public void NothingLeftToMove_SaysSo()
    {
        cards.Counts(new TopicCardCount(Gone, 1, 0, 0)).WithoutTopic(Own("Eins")).WithoutTopic()
            .Move(CallOutcome<MovedCards>.Ok(new MovedCards()));
        var page = Open();

        Assign(page, AssignAll(page), Vererbung);

        Assert.Equal("Alle Karten haben schon ein Thema.", Done(page).TextContent);
        Assert.Empty(page.FindAll(".loose-cards"));
    }

    [Fact]
    public void CardThatIsGone_LeavesTheList()
    {
        cards.Counts(new TopicCardCount(Gone, 2, 0, 0)).WithoutTopic(Own("Eins"), Own("Zwei")).WithoutTopic(CallOutcome<CardsWithoutTopic>.Failed())
            .Move(new CallOutcome<MovedCards>(CallResult.NotFound));
        var page = Open();
        page.Find(".card-front button").Click();

        Assign(page, page.Find(".card-panel .assign-topic"), Vererbung);

        Assert.Equal("Diese Karte gibt es nicht mehr.", Done(page).TextContent);
        Assert.Equal(["Zwei"], Fronts(page));
    }

    [Fact]
    public void FailedGroup_KeepsTheTopics_AndCanBeTriedAgain()
    {
        cards.Counts(new(Photosynthese, 1, 0, 0), new(Gone, 1, 0, 0))
            .WithoutTopic(CallOutcome<CardsWithoutTopic>.Failed(TraceId)).WithoutTopic(Own("Eins"));
        var page = Open();
        Assert.Contains("Die Karten ohne Thema ließen sich gerade nicht laden.", page.Find(".connection-problem").TextContent);
        Assert.Single(page.FindAll(".card-group"));

        page.Find(".state-actions button").Click();

        Assert.Equal(2, cards.LooseCalls);
        Assert.NotNull(page.Find(".loose-cards"));
        Assert.Empty(page.FindAll(".connection-problem"));
        Assert.Empty(page.FindAll(".state-actions"));
    }

    [Fact]
    public void WithoutAnyTopic_ThereIsNothingToChoose()
    {
        directory.Topics = CallOutcome<IReadOnlyList<TopicInfo>>.Ok([]);
        cards.Counts(new TopicCardCount(Gone, 1, 0, 0)).WithoutTopic(Own("Eins"));

        var page = Open();

        Assert.Contains("Du hast noch kein Thema, dem du sie zuordnen kannst.", page.Find(".loose-cards").TextContent);
        Assert.Equal("themen", page.Find(".loose-cards .state-actions a").GetAttribute("href"));
        Assert.Empty(page.FindAll(".assign-topic"));
    }

    private IRenderedComponent<CardList> Open(string query = "")
    {
        goals.List(Biologie, Genetik);
        Services.GetRequiredService<NavigationManager>().NavigateTo("karten" + query);
        return Render<CardList>();
    }

    private static void Assign(IRenderedComponent<CardList> page, IElement form, Guid topic)
    {
        var id = form.QuerySelector("select")!.Id;
        page.Find("#" + id).Change(topic.ToString());
        page.Find($"form:has(#{id})").Submit();
    }

    private static IElement Toggle(IRenderedComponent<CardList> page) => page.Find(".loose-cards-heading button");

    private static IElement AssignAll(IRenderedComponent<CardList> page) => page.Find(".loose-cards .assign-topic");

    private static IElement Done(IRenderedComponent<CardList> page) => page.Find(".loose-cards-done p");

    private static List<string> Fronts(IRenderedComponent<CardList> page) =>
        [.. page.FindAll(".card-front").Select(front => front.TextContent.Trim())];

    private static string? ReferenceId(IElement element) =>
        element.Attributes.Single(attribute => attribute.Name.StartsWith("blazor:elementreference", StringComparison.OrdinalIgnoreCase)).Value;

    private string? Focused() =>
        JSInterop.Invocations["Blazor._internal.domWrapper.focus"][^1].Arguments[0] is ElementReference reference ? reference.Id : null;

    private static CardInfo Own(string front) => new(Guid.NewGuid(), Gone, CardText.Own(front), CardText.Own("Antwort"), CardOrigins.Own);

    private static LearningGoalInfo Goal(string name) =>
        new(Guid.NewGuid(), LearningGoalValues.FreeLearning, name, null, null, null, "de", null, DateTime.UnixEpoch);
}