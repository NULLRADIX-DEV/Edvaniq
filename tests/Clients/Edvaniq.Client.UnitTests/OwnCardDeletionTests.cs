using Bunit;
using Bunit.TestDoubles;

using Edvaniq.Client.Core;
using Edvaniq.Client.UI.Pages;

using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Client.UnitTests;

// #1220: what happens to cards the user wrote when their topic goes along with a document
public sealed class OwnCardDeletionTests : BunitContext
{
    private const string Trace = "4bf92f3577b34da6a3ce929d0e0e4736";
    private const string Looking = "Wir schauen nach, ob Karten von dir betroffen sind …";

    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);
    private static readonly DocumentInfo Script = new(Guid.NewGuid(), "Skript", DocumentStatus.Ready, DateTimeOffset.UnixEpoch);
    private static readonly DocumentInfo Notes = new(Guid.NewGuid(), "Mitschrift", DocumentStatus.Ready, DateTimeOffset.UnixEpoch);
    private static readonly Guid Cells = Guid.NewGuid();
    private static readonly Guid Plants = Guid.NewGuid();
    private static readonly Guid Staying = Guid.NewGuid();

    private readonly FakeCards cards = new();
    private readonly FakeLearningMaterial material = new FakeLearningMaterial().Documents(Script, Notes);

    public OwnCardDeletionTests()
    {
        Services.AddSingleton<ICards>(cards);
        Services.AddSingleton<ILearningMaterial>(material);
        Services.AddSingleton<ILearningGoals>(new FakeLearningGoals());
        Services.AddSingleton<IReturnSignal>(new FakeReturnSignal());
        Services.AddSingleton(Timing(Wait));
        material.RemovedTopics = CallOutcome<IReadOnlyList<Guid>>.Ok([Cells, Plants]);
        JSInterop.Mode = JSRuntimeMode.Loose;
    }

    [Fact]
    public void Question_CountsTheCardsOfTopicsThatGo_AndKeepsThemByDefault()
    {
        Own((Cells, 2), (Plants, 1), (Staying, 5));

        var page = Ask();

        Assert.Equal("Zu den Themen, die wegfallen, gibt es 3 Karten von dir. Was soll mit ihnen passieren?", page.Find(".material-delete legend").TextContent);
        Assert.Equal(
            "Behaltene Karten pausieren, bis du sie einem anderen Thema zuordnest. Dein Lernverlauf dazu bleibt. Beim Mitlöschen geht er verloren.",
            page.Find(".material-delete .field-hint").TextContent);
        Assert.Equal(["Behalten", "Mitlöschen"], page.FindAll(".material-delete .choice label").Select(label => label.TextContent));
        Assert.True(Choice(page, "keep").HasAttribute("checked"));
        Assert.False(Choice(page, "delete").HasAttribute("checked"));
        Assert.DoesNotContain(Looking, page.Markup);
        Assert.Empty(material.Deleted);
    }

    [Fact]
    public void Question_WordsASingleCard()
    {
        Own((Cells, 1));

        Assert.Equal(
            "Zu den Themen, die wegfallen, gibt es eine Karte von dir. Was soll mit ihr passieren?",
            Ask().Find(".material-delete legend").TextContent);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("delete", true)]
    [InlineData("keep", false)]
    public void Choice_GoesAlongWithTheDeletion(string? chosen, bool expected)
    {
        Own((Cells, 2));
        material.Delete(CallOutcome<bool>.Ok(true));
        var page = Ask();
        if (chosen is not null)
        {
            Choice(page, "delete").Change("delete");
            Choice(page, chosen).Change(chosen);
        }

        Confirm(page);

        Assert.Equal([expected], material.Choices);
    }

    // The choice belongs to one document, the next one starts with "keep" again
    [Fact]
    public void Choice_IsForgotten_OnceTheWarningCloses()
    {
        Own((Cells, 2));
        var page = Ask();
        Choice(page, "delete").Change("delete");

        page.Find(".material-delete-cancel").Click();
        page.Find(".material-delete-open").Click();

        Assert.True(Choice(page, "keep").HasAttribute("checked"));
        Assert.False(Choice(page, "delete").HasAttribute("checked"));
    }

    [Theory]
    [InlineData("only cards of topics that stay")]
    [InlineData("no topics known")]
    [InlineData("no cards known")]
    public void WithoutAffectedCards_NobodyIsAsked_AndTheCardsStay(string why)
    {
        Own((why == "only cards of topics that stay" ? Staying : Cells, 2));
        if (why == "no topics known")
        {
            material.RemovedTopics = CallOutcome<IReadOnlyList<Guid>>.Failed(Trace);
        }

        if (why == "no cards known")
        {
            cards.Own = CallOutcome<IReadOnlyList<OwnCardsOfTopic>>.Failed(Trace);
        }

        material.Delete(CallOutcome<bool>.Ok(true));
        var page = Ask();
        Assert.Empty(page.FindAll(".material-delete legend"));
        Assert.Empty(page.FindAll(".material-delete .connection-problem"));

        Confirm(page);

        Assert.Equal([null], material.Choices);
        Assert.Equal(["Mitschrift"], Titles(page));
    }

    [Fact]
    public async Task PressedTooEarly_AsksFirst_AndDeletesNothingYet()
    {
        Own((Cells, 2));
        material.Delete(CallOutcome<bool>.Ok(true));
        cards.OwnGate = new TaskCompletionSource();
        var page = Ask();
        Assert.Equal(Looking, page.Find(".material-delete-looking").TextContent.Trim());

        var pressed = page.Find(".material-delete-confirm").ClickAsync();
        await page.Find(".material-delete-confirm").ClickAsync();
        var focused = Focused();
        cards.OwnGate.SetResult();
        await pressed;

        Assert.NotNull(page.Find(".material-delete legend"));
        Assert.Equal(focused + 1, Focused());
        Assert.Empty(material.Deleted);

        await page.Find(".material-delete-confirm").ClickAsync();
        Assert.Equal([false], material.Choices);
    }

    [Fact]
    public async Task PressedTooEarly_DeletesOnce_WhenNoCardIsAffected()
    {
        material.Delete(CallOutcome<bool>.Ok(true));
        cards.OwnGate = new TaskCompletionSource();
        var page = Ask();

        var pressed = page.Find(".material-delete-confirm").ClickAsync();
        Assert.Empty(material.Deleted);
        cards.OwnGate.SetResult();
        await pressed;

        Assert.Equal([null], material.Choices);
        Assert.Equal(["Mitschrift"], Titles(page));
    }

    [Fact]
    public async Task NobodyAnswers_DeletesWithoutAChoice()
    {
        Services.AddSingleton(Timing(TimeSpan.FromMilliseconds(50)));
        Own((Cells, 2));
        material.Delete(CallOutcome<bool>.Ok(true));
        cards.OwnGate = new TaskCompletionSource();
        var page = Ask();

        await page.Find(".material-delete-confirm").ClickAsync();

        Assert.Equal([Script.Id], material.Deleted);
        Assert.Equal([null], material.Choices);
        Assert.Equal(["Mitschrift"], Titles(page));
    }

    [Fact]
    public void Deletion_WaitsFiveSecondsAtMost() => Assert.Equal(TimeSpan.FromSeconds(5), RetryTiming.Default.OwnCardsWithin);

    // Opened again right away, the first press must not count for the new warning
    [Fact]
    public async Task ClosedWhileWaiting_DeletesNothing()
    {
        cards.OwnGate = new TaskCompletionSource();
        var page = Ask();
        var pressed = page.Find(".material-delete-confirm").ClickAsync();

        await page.Find(".material-delete-cancel").ClickAsync();
        await pressed;
        Assert.Empty(material.Deleted);
        await page.Find(".material-delete-open").ClickAsync();
        cards.OwnGate.SetResult();
        page.WaitForAssertion(() => Assert.DoesNotContain(Looking, page.Markup), Wait);

        Assert.Empty(material.Deleted);
        Assert.NotNull(page.Find(".material-delete-confirm"));
    }

    // The first try may have stored its choice already
    [Theory]
    [InlineData("delete", "Deine Karten werden mitgelöscht.")]
    [InlineData("keep", "Deine Karten bleiben.")]
    public void NoClearAnswer_FixesTheChoice(string chosen, string text)
    {
        Own((Cells, 2));
        material.Documents(CallOutcome<IReadOnlyList<DocumentInfo>>.Failed()).Delete(CallOutcome<bool>.Failed(Trace)).Delete(CallOutcome<bool>.Ok(true));
        var page = Ask();
        Choice(page, chosen).Change(chosen);

        Confirm(page);

        Assert.Empty(page.FindAll(".material-delete legend"));
        Assert.Equal(text, page.Find(".material-delete-choice").TextContent.Trim());

        Confirm(page);

        Assert.Equal([chosen == "delete", chosen == "delete"], material.Choices);
    }

    [Fact]
    public void StillThere_LetsTheUserChooseAgain()
    {
        Own((Cells, 2));
        material.Delete(CallOutcome<bool>.Failed(Trace)).Delete(CallOutcome<bool>.Ok(true));
        var page = Ask();
        Choice(page, "delete").Change("delete");
        Confirm(page);
        Assert.True(Choice(page, "delete").HasAttribute("checked"));

        Choice(page, "keep").Change("keep");
        Confirm(page);

        Assert.Equal([true, false], material.Choices);
    }

    [Fact]
    public async Task WhileItRuns_TheChoiceIsFixed()
    {
        Own((Cells, 2));
        material.Delete(CallOutcome<bool>.Ok(true));
        material.DeleteGate = new TaskCompletionSource();
        var page = Ask();

        var pressed = page.Find(".material-delete-confirm").ClickAsync();

        Assert.Empty(page.FindAll(".material-delete legend"));
        Assert.Equal("Deine Karten bleiben.", page.Find(".material-delete-choice").TextContent.Trim());
        material.DeleteGate.SetResult();
        await pressed;
    }

    private static RetryTiming Timing(TimeSpan ownCards) => RetryTiming.Default with
    {
        Interval = TimeSpan.FromMilliseconds(10),
        TopicsFollowFor = TimeSpan.Zero,
        OwnCardsWithin = ownCards,
    };

    private void Own(params (Guid Topic, int Cards)[] topics) =>
        cards.Own = CallOutcome<IReadOnlyList<OwnCardsOfTopic>>.Ok([.. topics.Select(topic => new OwnCardsOfTopic(topic.Topic, topic.Cards))]);

    // Opens the warning for the first document
    private IRenderedComponent<Topics> Ask()
    {
        SetRendererInfo(new RendererInfo("WebAssembly", isInteractive: true));
        var page = Render<Topics>();
        page.Find(".material-delete-open").Click();
        return page;
    }

    private int Focused() => JSInterop.Invocations.Count(call => call.Identifier.Contains("focus", StringComparison.OrdinalIgnoreCase));

    private static void Confirm(IRenderedComponent<Topics> page) => page.Find(".material-delete-confirm").Click();

    private static AngleSharp.Dom.IElement Choice(IRenderedComponent<Topics> page, string value) =>
        page.Find($".material-delete input[value={value}]");

    private static IEnumerable<string> Titles(IRenderedComponent<Topics> page) =>
        page.FindAll(".material-item-title").Select(title => title.TextContent);
}