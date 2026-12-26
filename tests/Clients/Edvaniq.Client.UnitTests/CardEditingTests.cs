using AngleSharp.Dom;

using Bunit;

using Edvaniq.Client.Core;
using Edvaniq.Client.UI.Pages;
using Edvaniq.Client.UI.Shell;

using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Client.UnitTests;

// #435: editing, suspending and deleting an open card of the list
public sealed class CardEditingTests : BunitContext
{
    private const string TraceId = "4bf92f3577b34da6a3ce929d0e0e4736";

    private static readonly Guid Topic = Guid.NewGuid();
    private static readonly CardInfo Card = new(
        Guid.NewGuid(), Topic, CardText.Markdown("Was **entsteht**?"), CardText.Answers("Sauerstoff\n\nATP"), CardOrigins.Mistake,
        Explanation: CardText.Markdown("Wasser wird gespalten."));

    private readonly FakeCards cards = new();
    private readonly SessionWatch session = new();
    private readonly Drafts drafts = new();

    public CardEditingTests()
    {
        Services.AddSingleton<ICards>(cards);
        Services.AddSingleton<ICardRequests>(new FakeCardRequests());
        Services.AddSingleton<ITopicDirectory>(new FakeTopicDirectory
        {
            Topics = CallOutcome<IReadOnlyList<TopicInfo>>.Ok([new(Topic, "Photosynthese", [])]),
        });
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

    [Fact]
    public void Form_StartsWithTheRawText_AndSaysWhatStartsAnew()
    {
        var page = OpenCard(Card with { PairId = Guid.NewGuid() });

        page.Find(".card-edit").Click();

        Assert.Equal(["Was **entsteht**?", "Sauerstoff\n\nATP", "Wasser wird gespalten."], page.FindAll("textarea").Select(field => field.GetAttribute("value")));
        var note = page.Find(".card-edit-form > p");
        Assert.Equal(
            "Änderst du Frage oder Antwort, beginnt der Lernverlauf dieser Karte neu. Die Erklärung zählt nicht dazu. Die Gegenrichtung bleibt, wie sie ist.",
            note.TextContent.Trim());
        Assert.Contains(note.Id!, page.Find("textarea").GetAttribute("aria-describedby")!, StringComparison.Ordinal);
        Assert.Empty(page.FindAll(".card-answer"));
    }

    [Fact]
    public void SavedText_ShowsAtOnce_AndCanNoLongerBeReported()
    {
        cards.Change(CallOutcome<CardInfo>.Ok(Card with { Front = CardText.Markdown("Neu?"), TextChanged = true }));
        var page = OpenCard(Card);
        Assert.Single(page.FindAll(".report-open"));
        page.Find(".card-edit").Click();
        Type(page, 0, "Neu?");

        page.Find(".card-edit-form").Submit();

        Assert.Equal([(Card.Id, new EditedCard("Neu?", "Sauerstoff\n\nATP", "Wasser wird gespalten."))], cards.Edited);
        Assert.Equal("Neu?", page.Find(".card-front").TextContent.Trim());
        Assert.Equal("Aktiv, Aus einer Frage, Von dir geändert", page.Find(".card-facts").TextContent);
        Assert.Contains("Die Karte ist gespeichert.", page.Find(".card-panel").TextContent);
        Assert.Empty(page.FindAll(".report-open"));
        Assert.Empty(page.FindAll(".card-edit-form"));
    }

    // Without an explanation there is no field, and nothing about it is sent
    [Fact]
    public void CardWithoutExplanation_LeavesItOut()
    {
        cards.Change(CallOutcome<CardInfo>.Ok(Card));
        var page = OpenCard(Card with { Explanation = null });
        page.Find(".card-edit").Click();
        Assert.Equal(2, page.FindAll("textarea").Count);

        Type(page, 1, "Nur Sauerstoff");
        page.Find(".card-edit-form").Submit();

        Assert.Null(Assert.Single(cards.Edited).Card.Explanation);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void NothingChanged_SendsNothing(bool save)
    {
        var page = OpenCard(Card);
        page.Find(".card-edit").Click();
        Type(page, 0, save ? "  Was **entsteht**? " : "Verworfen");

        if (save)
        {
            page.Find(".card-edit-form").Submit();
        }
        else
        {
            page.Find(".card-edit-ways [type=button]").Click();
        }

        Assert.Empty(cards.Edited);
        Assert.NotNull(page.Find(".card-answer"));
        page.Find(".card-edit").Click();
        Assert.Equal("Was **entsteht**?", page.Find("textarea").GetAttribute("value"));
    }

    [Fact]
    public void RefusedText_StaysWithTheReasonAtItsField()
    {
        cards.Change(new CallOutcome<CardInfo>(
            CallResult.Rejected, FieldErrors: new Dictionary<string, string> { [CardFields.Back] = "Die Antwort ist leer. Schreib eine Antwort auf die Karte." }));
        var page = OpenCard(Card);
        page.Find(".card-edit").Click();
        Type(page, 1, "");

        page.Find(".card-edit-form").Submit();

        Assert.EndsWith("Die Antwort ist leer. Schreib eine Antwort auf die Karte.", page.Find(".field-error").TextContent);
        Assert.Equal("true", page.FindAll("textarea")[1].GetAttribute("aria-invalid"));
    }

    [Fact]
    public void LostConnection_KeepsTheText_AndSavingAgainWorks()
    {
        cards.Change(CallOutcome<CardInfo>.Failed(TraceId)).Change(CallOutcome<CardInfo>.Ok(Card));
        var page = OpenCard(Card);
        page.Find(".card-edit").Click();
        Type(page, 0, "Neu?");
        page.Find(".card-edit-form").Submit();

        Assert.Contains("Die Karte wurde nicht gespeichert.", page.Find("[role=alert]").TextContent);
        Assert.Contains(TraceId, page.Find("[role=alert]").TextContent);
        Assert.Equal("Neu?", page.Find("textarea").GetAttribute("value"));

        page.Find(".card-edit-form").Submit();

        Assert.Equal(2, cards.Edited.Count);
        Assert.Empty(page.FindAll(".card-edit-form"));
    }

    [Fact]
    public void CardDeletedElsewhere_SaysSo()
    {
        cards.Change(new CallOutcome<CardInfo>(CallResult.NotFound));
        var page = OpenCard(Card);
        page.Find(".card-edit").Click();
        Type(page, 0, "Neu?");

        page.Find(".card-edit-form").Submit();

        Assert.Equal("Diese Karte gibt es nicht mehr.", page.Find(".card-gone").TextContent);
    }

    [Fact]
    public async Task EndedLogin_BringsTheTextBack()
    {
        cards.Change(CallOutcome<CardInfo>.SignedOut);
        var page = OpenCard(Card);
        page.Find(".card-edit").Click();
        Type(page, 0, "Neu?");
        page.Find(".card-edit-form").Submit();
        session.Report();
        await DisposeComponentsAsync();

        page = OpenCard(Card);

        Assert.Equal("Neu?", page.Find("textarea").GetAttribute("value"));
    }

    [Fact]
    public void Suspending_ChangesStateAndCount_AndGoesBack()
    {
        cards.Change(CallOutcome<CardInfo>.Ok(Card with { Suspended = true })).Change(CallOutcome<CardInfo>.Ok(Card));
        var page = OpenCard(Card, new TopicCardCount(Topic, 1, 1, 0));

        page.Find(".card-suspend").Click();

        Assert.StartsWith("Ausgesetzt", page.Find(".card-facts").TextContent);
        Assert.Equal("1 Karte, 1 ausgesetzt", page.Find(".card-group-count").TextContent);
        Assert.Contains("Die Karte ist ausgesetzt.", page.Find(".card-panel").TextContent);
        Assert.Equal("Karte wieder aufnehmen: Was entsteht?", page.Find(".card-suspend").GetAttribute("aria-label"));

        page.Find(".card-suspend").Click();

        Assert.Equal([(Card.Id, true), (Card.Id, false)], cards.SuspensionsAsked);
        Assert.Contains("Die Karte ist wieder dabei.", page.Find(".card-panel").TextContent);
    }

    // #1403: with several cards open, a list of all buttons tells them apart
    [Fact]
    public void Buttons_NameTheirCard()
    {
        var page = OpenCard(Card, null, Card with { Id = Guid.NewGuid(), Front = CardText.Own("Was bleibt?") });
        page.FindAll(".card-front button")[1].Click();

        static string[] Names(string question) =>
            [$"Karte melden: {question}", $"Karte bearbeiten: {question}", $"Karte aussetzen: {question}", $"Karte löschen: {question}"];
        Assert.Equal([.. Names("Was entsteht?"), .. Names("Was bleibt?")], page.FindAll(".report-open, .card-action").Select(button => button.GetAttribute("aria-label")));
        Assert.Equal(["Melden", "Bearbeiten", "Aussetzen", "Löschen"], page.FindAll(".report-open, .card-action").Take(4).Select(button => button.TextContent.Trim()));

        page.Find(".card-delete-open").Click();

        Assert.Equal(("Löschen", "Karte löschen: Was entsteht?"), (page.Find(".card-delete-yes").TextContent, page.Find(".card-delete-yes").GetAttribute("aria-label")));
    }

    [Fact]
    public void SuspendingThatFails_LeavesTheCard()
    {
        cards.Change(CallOutcome<CardInfo>.Failed(TraceId));
        var page = OpenCard(Card);

        page.Find(".card-suspend").Click();

        Assert.Contains("Das hat nicht geklappt.", page.Find(".card-panel [role=status]").TextContent);
        Assert.StartsWith("Aktiv", page.Find(".card-facts").TextContent);
    }

    // The same end for a card that was gone already
    [Theory]
    [InlineData(CallResult.Ok)]
    [InlineData(CallResult.NotFound)]
    public void Deleting_AsksFirst_AndLeavesANote(CallResult result)
    {
        cards.Deletion(result);
        var page = OpenCard(Card, new TopicCardCount(Topic, 0, 0, 0));

        page.Find(".card-delete-open").Click();

        Assert.Empty(cards.Deleted);
        Assert.Contains("Ihr Lernverlauf geht mit. Das lässt sich nicht rückgängig machen.", page.Find(".card-delete").TextContent);
        Assert.Equal(ReferenceId(page.Find(".card-delete-heading")), Focused());

        page.Find(".card-delete-yes").Click();

        Assert.Equal([Card.Id], cards.Deleted);
        Assert.Equal("Karte gelöscht.", page.Find(".card-gone").TextContent);
        Assert.Equal(ReferenceId(page.Find(".card-gone span")), Focused());
    }

    [Fact]
    public void DeletingThatFails_AsksOn_AndCancelKeepsTheCard()
    {
        cards.Deletion(CallResult.Failed);
        var page = OpenCard(Card);
        page.Find(".card-delete-open").Click();
        page.Find(".card-delete-yes").Click();
        Assert.Contains("Die Karte ließ sich gerade nicht löschen.", page.Find(".card-delete [role=alert]").TextContent);

        page.FindAll(".card-delete button")[1].Click();

        Assert.Empty(page.FindAll(".card-delete"));
        Assert.Single(page.FindAll(".card-front"));
    }

    [Fact]
    public void Escape_ClosesTheQuestion_AndKeepsTheCard()
    {
        var page = OpenCard(Card);
        page.Find(".card-delete-open").Click();

        page.Find(".card-delete-heading").KeyDown("Escape");

        Assert.Empty(page.FindAll(".card-delete"));
        Assert.Equal(ReferenceId(page.Find(".card-delete-open")), Focused());
        Assert.Empty(cards.Deleted);
    }

    [Fact]
    public async Task Escape_DoesNothing_WhileTheCardIsDeleted()
    {
        cards.DeleteGate = new TaskCompletionSource();
        var page = OpenCard(Card, new TopicCardCount(Topic, 0, 0, 0));
        await page.Find(".card-delete-open").ClickAsync();
        var deleting = page.Find(".card-delete-yes").ClickAsync();

        await page.Find(".card-delete-yes").KeyDownAsync("Escape");

        Assert.Equal("Wird gelöscht …", page.Find(".card-delete-yes").TextContent);
        cards.DeleteGate.SetResult();
        await deleting;
        Assert.Equal("Karte gelöscht.", page.Find(".card-gone").TextContent);
    }

    [Fact]
    public void DeletingOneDirection_KeepsTheOther()
    {
        var card = Card with { PairId = Guid.NewGuid() };
        var page = OpenCard(card, new TopicCardCount(Topic, 1, 0, 0), card with { Id = Guid.NewGuid(), Front = CardText.Markdown("Zurück") });
        page.Find(".card-delete-open").Click();
        Assert.Contains("Die Gegenrichtung bleibt, wie sie ist.", page.Find(".card-delete").TextContent);

        page.Find(".card-delete-yes").Click();

        Assert.Equal("Zurück", Assert.Single(page.FindAll(".card-front")).TextContent.Trim());
        page.Find(".card-front button").Click();
        page.Find(".card-delete-open").Click();
        Assert.DoesNotContain("Gegenrichtung", page.Find(".card-delete").TextContent);
    }

    // It pauses anyway, and its note must outlive the list it leaves
    [Fact]
    public void CardWithoutTopic_CanBeEditedAndDeleted_ButNotSuspended()
    {
        var first = Card with { Origin = CardOrigins.Own, Front = CardText.Own("Eins"), Back = CardText.Own("1"), Explanation = null };
        var second = first with { Id = Guid.NewGuid(), Front = CardText.Own("Zwei") };
        cards.Counts(new TopicCardCount(Guid.NewGuid(), 2, 0, 0)).WithoutTopic(first, second).WithoutTopic(second)
            .Change(CallOutcome<CardInfo>.Ok(first with { Front = CardText.Own("Neu") }));
        var page = Render<CardList>();
        page.Find(".card-front button").Click();
        Assert.Empty(page.FindAll(".card-suspend"));

        page.Find(".card-edit").Click();
        Type(page, 0, "Neu");
        page.Find(".card-edit-form").Submit();
        Assert.Equal(["Neu", "Zwei"], page.FindAll(".card-front").Select(front => front.TextContent.Trim()));

        page.Find(".card-delete-open").Click();
        page.Find(".card-delete-yes").Click();

        Assert.Equal(["Zwei"], page.FindAll(".card-front").Select(front => front.TextContent.Trim()));
        Assert.Equal("Karte gelöscht.", page.Find(".loose-cards-done p").TextContent);
        Assert.Equal(ReferenceId(page.Find(".loose-cards-done p")), Focused());
    }

    private IRenderedComponent<CardList> OpenCard(CardInfo card, TopicCardCount? after = null, params CardInfo[] more)
    {
        cards.Counts(new TopicCardCount(Topic, 1 + more.Length, 0, 0)).Page(null, [card, .. more]);
        if (after is not null)
        {
            cards.Counts(after);
        }

        Services.GetRequiredService<NavigationManager>().NavigateTo("karten?thema=" + Topic);
        var page = Render<CardList>();
        page.Find(".card-front button").Click();
        return page;
    }

    private static void Type(IRenderedComponent<CardList> page, int field, string text) => page.FindAll("textarea")[field].Change(text);

    private static string? ReferenceId(IElement element) =>
        element.Attributes.Single(attribute => attribute.Name.StartsWith("blazor:elementreference", StringComparison.OrdinalIgnoreCase)).Value;

    private string? Focused() =>
        JSInterop.Invocations["Blazor._internal.domWrapper.focus"][^1].Arguments[0] is ElementReference reference ? reference.Id : null;
}