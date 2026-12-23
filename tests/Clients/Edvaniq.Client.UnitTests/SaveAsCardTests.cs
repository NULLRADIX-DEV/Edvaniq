using Bunit;

using Edvaniq.Client.Core;
using Edvaniq.Client.UI.Feedback;
using Edvaniq.Client.UI.Pages;

using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Client.UnitTests;

// #451: the button that keeps a question as a flashcard
public sealed class SaveAsCardTests : BunitContext
{
    private static readonly Guid Answer = Guid.Parse("0b6f7a1e-6a5d-4a8e-9a11-2b9f1c3d4e01");

    [Theory]
    [InlineData(false, FeedbackTexts.SaveCard.Done)]
    [InlineData(true, FeedbackTexts.SaveCard.AlreadySaved)]
    public void Saved_SaysSo_AndSendsNothingMore(bool alreadySaved, string message)
    {
        var cards = new FakeCards().Answer(CallOutcome<SavedCard>.Ok(new SavedCard(alreadySaved)));
        var view = RenderFor(cards);
        Assert.Equal(FeedbackTexts.SaveCard.Button, Button(view).TextContent);
        Assert.Equal("", Status(view));

        Button(view).Click();
        Button(view).Click();

        Assert.Equal([Answer], cards.Saved);
        Assert.Equal(message, Status(view));
        Assert.Equal(FeedbackTexts.SaveCard.Saved, Button(view).TextContent);
        AssertKeepsTheFocus(view, settled: true);
    }

    [Fact]
    public void DoubleClick_SendsOnce_AndTheButtonStaysReachable()
    {
        var gate = new TaskCompletionSource();
        var cards = new FakeCards { Gate = gate };
        var view = RenderFor(cards);

        Button(view).Click();
        Assert.Equal(FeedbackTexts.SaveCard.Saving, Button(view).TextContent);
        AssertKeepsTheFocus(view, settled: false);
        Button(view).Click();
        gate.SetResult();

        view.WaitForAssertion(() => Assert.Equal(FeedbackTexts.SaveCard.Done, Status(view)));
        Assert.Single(cards.Saved);
    }

    [Fact]
    public void Failure_OffersARetry_ThatSendsTheSameAnswer()
    {
        const string trace = "4bf92f3577b34da6a3ce929d0e0e4736";
        var cards = new FakeCards().Answer(CallOutcome<SavedCard>.Failed(trace));
        var view = RenderFor(cards);

        Button(view).Click();

        Assert.Contains(FeedbackTexts.SaveCard.NotThrough, Status(view), StringComparison.Ordinal);
        Assert.Contains(FeedbackTexts.Connection.Advice, Status(view), StringComparison.Ordinal);
        Assert.Contains(trace, Status(view), StringComparison.Ordinal);
        Assert.Equal(FeedbackTexts.Connection.Retry, Button(view).TextContent);
        AssertKeepsTheFocus(view, settled: false);

        Button(view).Click();

        Assert.Equal([Answer, Answer], cards.Saved);
        Assert.Equal(FeedbackTexts.SaveCard.Done, Status(view));
    }

    [Fact]
    public void Limit_ShowsItsSentence()
    {
        var view = RenderFor(new FakeCards().Answer(new CallOutcome<SavedCard>(CallResult.Limited)));

        Button(view).Click();

        Assert.Contains(CallProblem.TooMany, Status(view), StringComparison.Ordinal);
        Assert.Equal(FeedbackTexts.Connection.Retry, Button(view).TextContent);
    }

    [Theory]
    [InlineData(CardRefusal.Flagged, FeedbackTexts.SaveCard.Flagged)]
    [InlineData(CardRefusal.TooLong, FeedbackTexts.SaveCard.TooLong)]
    [InlineData(CardRefusal.Removed, FeedbackTexts.SaveCard.Removed)]
    [InlineData(CardRefusal.NotWrong, FeedbackTexts.SaveCard.Refused)]
    [InlineData(CardRefusal.Other, FeedbackTexts.SaveCard.Refused)]
    [InlineData(null, FeedbackTexts.SaveCard.Refused)]
    public void Refusal_SaysWhy_AndIsFinal(CardRefusal? refusal, string message)
    {
        var cards = new FakeCards().Answer(refusal is { } code
            ? new CallOutcome<SavedCard>(CallResult.Rejected, new SavedCard(Refusal: code))
            : new CallOutcome<SavedCard>(CallResult.NotFound));
        var view = RenderFor(cards);

        Button(view).Click();
        Button(view).Click();

        Assert.Single(cards.Saved);
        Assert.Equal(message, Status(view));
        Assert.Equal(FeedbackTexts.SaveCard.Button, Button(view).TextContent);
        AssertKeepsTheFocus(view, settled: true);
    }

    [Fact]
    public void SignedOut_SaysTheCardIsNotSaved_AndCanBeTriedAgain()
    {
        var cards = new FakeCards().Answer(CallOutcome<SavedCard>.SignedOut);
        var view = RenderFor(cards);

        Button(view).Click();
        Assert.Equal(FeedbackTexts.SaveCard.SignedOut, Status(view));

        Button(view).Click();
        Assert.Equal(FeedbackTexts.SaveCard.Done, Status(view));
    }

    [Fact]
    public async Task GoingOnMeanwhile_DoesNotCancelTheCall()
    {
        var gate = new TaskCompletionSource();
        var cards = new FakeCards { Gate = gate };
        var view = RenderFor(cards);
        Button(view).Click();

        await DisposeComponentsAsync();
        gate.SetResult();

        Assert.Single(cards.Saved);
        Assert.False(cards.LastToken.CanBeCanceled);
    }

    private IRenderedComponent<SaveAsCard> RenderFor(FakeCards cards)
    {
        Services.AddSingleton<ICards>(cards);
        return Render<SaveAsCard>(parameters => parameters.Add(p => p.AnswerId, Answer));
    }

    private static AngleSharp.Dom.IElement Button(IRenderedComponent<SaveAsCard> view) => view.Find("button");

    private static string Status(IRenderedComponent<SaveAsCard> view) =>
        string.Join(' ', view.Find("[role=status]").TextContent.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    // A disabled button would drop the keyboard focus
    private static void AssertKeepsTheFocus(IRenderedComponent<SaveAsCard> view, bool settled)
    {
        Assert.False(Button(view).HasAttribute("disabled"));
        Assert.Equal(settled ? "true" : null, Button(view).GetAttribute("aria-disabled"));
    }
}