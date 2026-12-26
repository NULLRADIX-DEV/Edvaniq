using AngleSharp.Dom;

using Bunit;

using Edvaniq.Client.Core;
using Edvaniq.Client.UI.Pages;
using Edvaniq.Client.UI.Shell;

using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Client.UnitTests;

// #435: writing a card, and the ways to the form
public sealed class NewCardTests : BunitContext
{
    private const string TraceId = "4bf92f3577b34da6a3ce929d0e0e4736";

    private static readonly Guid Photosynthese = Guid.NewGuid();
    private static readonly Guid Zellatmung = Guid.NewGuid();
    private static readonly Guid Hidden = Guid.NewGuid();
    private static readonly Guid Darunter = Guid.NewGuid();

    private readonly FakeCards cards = new();
    private readonly FakeTopicDirectory directory = new()
    {
        Topics = CallOutcome<IReadOnlyList<TopicInfo>>.Ok(
        [
            new(Photosynthese, "Photosynthese", []),
            new(Zellatmung, "Zellatmung", []),
            new(Hidden, "Ausgeblendet", [new(Darunter, "Darunter")], Hidden: true),
        ]),
    };
    private readonly SessionWatch session = new();
    private readonly Drafts drafts = new();

    public NewCardTests()
    {
        Services.AddSingleton<ICards>(cards);
        Services.AddSingleton<ICardRequests>(new FakeCardRequests());
        Services.AddSingleton<ITopicDirectory>(directory);
        var goals = new FakeLearningGoals();
        goals.List(Array.Empty<LearningGoalInfo>());
        Services.AddSingleton<ILearningGoals>(goals);
        Services.AddSingleton<ILearningMaterial>(new FakeLearningMaterial());
        Services.AddSingleton<ISources>(new FakeSources());
        Services.AddSingleton(session);
        Services.AddSingleton(drafts);
        drafts.Claim("ben");
        JSInterop.Mode = JSRuntimeMode.Loose;
        SetRendererInfo(new RendererInfo("WebAssembly", isInteractive: true));
    }

    [Theory]
    [InlineData(false, "Die Karte ist gespeichert.")]
    [InlineData(true, "Beide Karten sind gespeichert.")]
    public void SavedCard_LeavesTheFormReadyForTheNext(bool both, string text)
    {
        var page = Open(Photosynthese);
        page.Find("#new-card-both").Change(both);

        Save(page, "Was entsteht?", "Sauerstoff");

        Assert.Equal([new NewCard(Photosynthese, "Was entsteht?", "Sauerstoff", both)], cards.Created);
        Assert.EndsWith(text, page.Find("[role=status]").TextContent.Trim());
        Assert.Equal((Photosynthese.ToString(), "", ""), Entries(page));
        Assert.Equal("karten?thema=" + Photosynthese, page.Find(".new-card-ways a").GetAttribute("href"));
    }

    [Fact]
    public void WithoutATopic_NothingIsSent()
    {
        var page = Open();

        Save(page, "Frage", "Antwort");

        Assert.Empty(cards.Created);
        Assert.EndsWith("Wähl zuerst ein Thema.", page.Find("#new-card-topic-error").TextContent);
        Assert.Equal("karten", page.Find(".new-card-ways a").GetAttribute("href"));
    }

    [Fact]
    public void HiddenTopic_IsNoChoice()
    {
        var page = Open(Hidden);

        Assert.Equal(["Bitte wählen", "Photosynthese", "Zellatmung"], page.FindAll("option").Select(option => option.TextContent.Trim()));
        Assert.Equal("", page.Find("select").GetAttribute("value"));
    }

    [Fact]
    public void RefusedText_StaysWithTheReasonsAtItsFields()
    {
        cards.Creation(new CallOutcome<CreatedCards>(
            CallResult.Rejected, FieldErrors: new Dictionary<string, string> { [CardFields.Front] = "Die Frage ist leer.", [CardFields.Back] = "Zu lang." }));
        var page = Open(Photosynthese);

        Save(page, "", "Antwort");

        Assert.EndsWith("Die Frage ist leer.", page.Find("#new-card-front-error").TextContent);
        Assert.EndsWith("Zu lang.", page.Find("#new-card-back-error").TextContent);
        Assert.Equal((Photosynthese.ToString(), "", "Antwort"), Entries(page));
    }

    // Its material may be deleted while the form is open
    [Theory]
    [InlineData(TopicRefusal.TopicGone, "Dieses Thema gibt es nicht mehr. Wähl ein anderes.")]
    [InlineData(TopicRefusal.TopicHidden, "Dieses Thema ist ausgeblendet. Wähl ein anderes oder blende es zuerst ein.")]
    public void TopicThatWentAway_KeepsTheText(TopicRefusal refusal, string text)
    {
        cards.Creation(new CallOutcome<CreatedCards>(CallResult.Rejected, new CreatedCards(Refusal: refusal)));
        var page = Open(Photosynthese);

        Save(page, "Frage", "Antwort");

        Assert.EndsWith(text, page.Find("#new-card-topic-error").TextContent);
        Assert.Equal((Photosynthese.ToString(), "Frage", "Antwort"), Entries(page));
    }

    // Trying again could make a second card, so the page sends the user to look first
    [Fact]
    public async Task LostAnswer_KeepsTheText_EvenOnTheWayToTheListAndBack()
    {
        cards.Creation(CallOutcome<CreatedCards>.Failed(TraceId));
        var page = Open(Photosynthese);

        Save(page, "Frage", "Antwort");

        var alert = page.Find("[role=alert]").TextContent;
        Assert.Contains("Wir wissen nicht, ob die Karte angelegt wurde. Sieh zuerst in deinen Karten nach.", alert);
        Assert.Contains(TraceId, alert);
        Assert.Equal((Photosynthese.ToString(), "Frage", "Antwort"), Entries(page));
        Assert.Equal("karten?thema=" + Photosynthese, page.Find(".new-card-ways a").GetAttribute("href"));

        await DisposeComponentsAsync();
        page = Open();
        Assert.Equal((Photosynthese.ToString(), "Frage", "Antwort"), Entries(page));

        page.Find("form").Submit();
        Assert.Equal(2, cards.Created.Count);
        Assert.Equal((Photosynthese.ToString(), "", ""), Entries(page));
    }

    [Fact]
    public void RefusalBeforeSaving_SaysThatNothingChanged()
    {
        cards.Creation(new CallOutcome<CreatedCards>(CallResult.Failed, new CreatedCards(Refusal: TopicRefusal.Unavailable), TraceId));
        var page = Open(Photosynthese);

        Save(page, "Frage", "Antwort");

        Assert.Contains("Es hat sich nichts geändert. Versuch es noch einmal.", page.Find("[role=alert]").TextContent);
        Assert.Empty(page.FindAll(".new-card-unsure"));
    }

    [Fact]
    public async Task EndedLogin_BringsTheTextBack()
    {
        cards.Creation(CallOutcome<CreatedCards>.SignedOut);
        var page = Open(Zellatmung);
        Save(page, "Frage", "Antwort");
        session.Report();
        await DisposeComponentsAsync();

        Assert.Equal((Zellatmung.ToString(), "Frage", "Antwort"), Entries(Open()));
    }

    [Fact]
    public async Task TextLeftBehind_DoesNotComeBack()
    {
        var page = Open(Photosynthese);
        page.Find("#new-card-front").Change("Verworfen");
        await DisposeComponentsAsync();

        Assert.Equal((Photosynthese.ToString(), "", ""), Entries(Open(Photosynthese)));
    }

    [Fact]
    public void WithoutAnyTopic_ThePageLeadsToTheTopics()
    {
        directory.Topics = CallOutcome<IReadOnlyList<TopicInfo>>.Ok([]);

        var page = Open();

        Assert.Contains("Eine Karte braucht ein Thema, und du hast noch keins.", page.Find("[role=status]").TextContent);
        Assert.Equal("themen", page.Find(".state-actions a").GetAttribute("href"));
        Assert.Empty(page.FindAll("form"));
    }

    [Fact]
    public void TopicsThatDoNotLoad_CanBeTriedAgain()
    {
        var topics = directory.Topics;
        directory.Topics = CallOutcome<IReadOnlyList<TopicInfo>>.Failed(TraceId);
        var page = Open();
        Assert.Contains("Deine Themen ließen sich gerade nicht laden.", page.Find("[role=status]").TextContent);

        directory.Topics = topics;
        page.Find(".state-actions button").Click();

        Assert.Single(page.FindAll("form"));
    }

    [Fact]
    public void List_LeadsToTheForm_ButNotForAHiddenTopic()
    {
        cards.Counts(new(Photosynthese, 1, 0, 0), new(Hidden, 1, 0, 0), new(Darunter, 1, 0, 0));
        var page = OpenList();
        foreach (var name in new[] { "Photosynthese", "Ausgeblendet", "Darunter" })
        {
            page.FindAll(".card-group-heading button").Single(button => button.TextContent.Trim() == name).Click();
        }

        Assert.Equal(
            [("Neue Karte", "karten/neu"), ("Neue Karte zu „Photosynthese“", "karten/neu?thema=" + Photosynthese)],
            page.FindAll(".new-card-link").Select(link => (link.TextContent.Trim(), link.GetAttribute("href")!)));
    }

    [Fact]
    public void TopicWithoutCards_LeadsToItsFirstOne()
    {
        cards.Counts(new TopicCardCount(Photosynthese, 1, 0, 0));

        var page = OpenList("?thema=" + Zellatmung);

        Assert.Equal("karten/neu?thema=" + Zellatmung, page.Find(".new-card-link").GetAttribute("href"));
    }

    private IRenderedComponent<NewCardPage> Open(Guid? topic = null)
    {
        Services.GetRequiredService<NavigationManager>().NavigateTo(NewCardPage.LinkTo(topic));
        return Render<NewCardPage>();
    }

    private IRenderedComponent<CardList> OpenList(string query = "")
    {
        Services.GetRequiredService<NavigationManager>().NavigateTo("karten" + query);
        return Render<CardList>();
    }

    private static void Save(IRenderedComponent<NewCardPage> page, string front, string back)
    {
        page.Find("#new-card-front").Change(front);
        page.Find("#new-card-back").Change(back);
        page.Find("form").Submit();
    }

    private static (string? Topic, string? Front, string? Back) Entries(IRenderedComponent<NewCardPage> page) =>
        (page.Find("select").GetAttribute("value"), Text(page.Find("#new-card-front")), Text(page.Find("#new-card-back")));

    private static string Text(IElement field) => field.GetAttribute("value") ?? "";
}