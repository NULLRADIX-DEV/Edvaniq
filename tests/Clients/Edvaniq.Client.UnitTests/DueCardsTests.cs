using Bunit;

using Edvaniq.Client.Core;
using Edvaniq.Client.UI.Feedback;
using Edvaniq.Client.UI.Pages;
using Edvaniq.Client.UI.Shell;

using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Client.UnitTests;

// #460: the due cards on Home and the way into learning them
public sealed class DueCardsTests : BunitContext
{
    private const string TraceId = "4bf92f3577b34da6a3ce929d0e0e4736";

    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);
    private static readonly Guid Topic = Guid.Parse("5f0c4a3e-1b2d-4c5e-8f9a-0b1c2d3e4f50");

    private readonly FakeCards cards = new();
    private readonly FakeReturnSignal signal = new();

    public DueCardsTests()
    {
        JSInterop.AllowFocusRescue();
        Services.AddSingleton<ICards>(cards);
        Services.AddSingleton<IReturnSignal>(signal);
    }

    // A27
    [Theory]
    [InlineData(1, 0, "1 Karte für heute", null)]
    [InlineData(3, 0, "3 Karten für heute", null)]
    [InlineData(1, 1, "1 von 2 für heute", null)]
    [InlineData(12, 28, "12 von 40 für heute", null)]
    public void DueCards_AreCounted_AndLeadIntoLearning(int today, int remaining, string count, string? hint)
    {
        cards.Today(remaining, Due(today));

        var page = Render<DueCards>();

        AssertSays(page, count, hint, "Karten lernen", "karten/lernen");
        Assert.Contains("button-secondary", page.Find("a").ClassList);
    }

    // The learn page asks without a limit too, so both mean the same round
    [Fact]
    public void Count_IsTheRoundOfTheLearnPage()
    {
        cards.Today(0, Due(3));

        Render<DueCards>();

        Assert.Equal((null, null), Assert.Single(cards.Listed));
    }

    [Fact]
    public void NothingLeftForToday_StillLeadsOn()
    {
        cards.Today(7);

        AssertSays(Render<DueCards>(), "Für heute genug.", "Die übrigen Karten bleiben fällig und kommen wieder.", "Karten lernen", "karten/lernen");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void NothingDue_LeadsToTheCards_AlsoWithoutTheirNumber(bool counted)
    {
        cards.Counts(counted
            ? CallOutcome<IReadOnlyList<TopicCardCount>>.Ok([new TopicCardCount(Topic, 4, 0, 0)])
            : CallOutcome<IReadOnlyList<TopicCardCount>>.Failed());

        AssertSays(Render<DueCards>(), "Gerade ist keine Karte fällig.", null, "Karten ansehen", "karten");
    }

    [Fact]
    public void WithoutAnyCard_LeadsToWhereTheyAreMade() =>
        AssertSays(Render<DueCards>(), "Du hast noch keine Karten.", "Karten entstehen aus deinem Material.", "Karten erstellen", "karten");

    // Home already says that it loads
    [Fact]
    public void Loading_KeepsTheHeading_AndIsNotAnnounced()
    {
        var gate = new TaskCompletionSource();
        cards.ListGates.Enqueue(gate);
        cards.Today(0, Due(2));

        var page = Render<DueCards>();

        Assert.Equal("Fällige Karten", page.Find("h2").TextContent);
        Assert.Contains(FeedbackTexts.LearnCards.Loading, page.Markup);
        Assert.Equal("", Status(page));
        Assert.Empty(page.FindAll("a, button"));

        gate.SetResult();

        page.WaitForAssertion(() => AssertSays(page, "2 Karten für heute", null, "Karten lernen", "karten/lernen"), Wait);
        Assert.Equal("", Status(page));
        Assert.DoesNotContain(FeedbackTexts.LearnCards.Loading, page.Markup);
    }

    [Fact]
    public void Limit_SaysToWait_AndTriesAgain()
    {
        cards.Today(new CallOutcome<TodaysCards>(CallResult.Limited)).Today(0, Due(3));
        var page = Render<DueCards>();

        Assert.Equal("Warte einen Moment.", Status(page));
        Assert.Equal(FeedbackTexts.Connection.Retry, page.Find("button").TextContent);

        page.Find("button").Click();

        AssertSays(page, "3 Karten für heute", null, "Karten lernen", "karten/lernen");
        Assert.Equal("", Status(page));
    }

    [Fact]
    public void Failure_SaysSo_AndTriesAgain()
    {
        cards.Today(CallOutcome<TodaysCards>.Failed(TraceId)).Today(CallOutcome<TodaysCards>.Failed()).Today(0, Due(3));
        var page = Render<DueCards>();

        Assert.Contains("Nicht geladen.", Status(page));
        Assert.Contains(TraceId, Status(page));
        Assert.Empty(page.FindAll("a"));

        page.Find("button").Click();
        Assert.Equal("Nicht geladen.", Status(page));
        Assert.Equal(FeedbackTexts.Connection.Retry, page.Find("button").TextContent);

        page.Find("button").Click();
        AssertSays(page, "3 Karten für heute", null, "Karten lernen", "karten/lernen");
        Assert.Equal("", Status(page));
        Assert.Empty(page.FindAll("button"));
    }

    [Fact]
    public void Retry_KeepsItsButton_WhileItRuns()
    {
        cards.Today(CallOutcome<TodaysCards>.Failed()).Today(0, Due(3));
        var page = Render<DueCards>();
        var gate = new TaskCompletionSource();
        cards.ListGates.Enqueue(gate);

        page.Find("button").Click();

        Assert.Equal(FeedbackTexts.Connection.Retrying, page.Find("button").TextContent);
        Assert.Equal("", Status(page));

        gate.SetResult();
        page.WaitForAssertion(() => Assert.Single(page.FindAll("a.button-secondary")), Wait);
    }

    [Fact]
    public void SignedOut_LeavesItToTheShell()
    {
        cards.Today(CallOutcome<TodaysCards>.SignedOut);

        Assert.Equal("", Render<DueCards>().Markup.Trim());
    }

    // Cards learned in another tab. The old number stays until the new one is there.
    [Fact]
    public void Return_BringsTheNewNumber()
    {
        cards.Today(0, Due(3)).Today(0, Due(1));
        var page = Render<DueCards>();
        var gate = new TaskCompletionSource();
        cards.ListGates.Enqueue(gate);

        signal.Return();

        page.WaitForAssertion(() => Assert.Equal(2, cards.Listed.Count), Wait);
        Assert.Equal("3 Karten für heute", page.Find(".due-cards-count").TextContent);
        Assert.DoesNotContain(FeedbackTexts.LearnCards.Loading, page.Markup);

        gate.SetResult();
        page.WaitForAssertion(() => Assert.Equal("1 Karte für heute", page.Find(".due-cards-count").TextContent), Wait);
    }

    [Theory]
    [InlineData(CallResult.Failed)]
    [InlineData(CallResult.Limited)]
    [InlineData(CallResult.SignedOut)]
    public void Return_ThatFails_KeepsTheNumber(CallResult result)
    {
        cards.Today(0, Due(3)).Today(new CallOutcome<TodaysCards>(result));
        var page = Render<DueCards>();

        signal.Return();

        page.WaitForAssertion(() => Assert.Equal(2, cards.Listed.Count), Wait);
        AssertSays(page, "3 Karten für heute", null, "Karten lernen", "karten/lernen");
        Assert.Equal("", Status(page));
    }

    // Plan, cards and weaknesses load at once, a screen reader hears it once
    [Fact]
    public void Home_SaysOnlyOnceThatItLoads()
    {
        cards.ListGates.Enqueue(new TaskCompletionSource());

        var home = RenderHome(new FakeTodayPlan { Gate = new TaskCompletionSource() }, new FakeLearningProgress { Gate = new TaskCompletionSource() });

        Assert.Equal(3, home.FindAll(".loading").Count);
        Assert.Equal("Wird geladen …", Assert.Single(home.FindAll("[role=status]"), region => region.TextContent.Trim().Length > 0).TextContent.Trim());
    }

    [Fact]
    public void Home_KeepsPlanAndWeaknesses_WithoutFlashcards()
    {
        cards.Today(CallOutcome<TodaysCards>.Failed()).Counts(CallOutcome<IReadOnlyList<TopicCardCount>>.Failed());
        var block = Guid.NewGuid();
        var plans = new FakeTodayPlan().Answer(new TodayPlan(
            new DateOnly(2026, 11, 11), [new PlanBlock(Topic, 15, BlockKind.Learn, Id: block)], null, true, [], [], DailyGoal: DailyGoal.Open, NextBlockId: block));

        var home = RenderHome(plans, new FakeLearningProgress().Answer(new TopicProgress(Topic, 30, TopicState.Weakness, null)));

        Assert.Single(home.FindAll(".due-cards button"));
        Assert.Equal(["learn-now-button", "weakness-link"], home.FindAll(".learn-now-button, .weakness-link").Select(link => link.ClassList.Last()));
        Assert.Empty(home.FindAll(".connection-problem"));
    }

    private IRenderedComponent<Home> RenderHome(FakeTodayPlan plans, FakeLearningProgress progress)
    {
        Services.AddSingleton<ITodayPlan>(plans);
        Services.AddSingleton<ILearningGoals>(new FakeLearningGoals());
        Services.AddSingleton<IHomeStatistics>(new FakeHomeStatistics());
        Services.AddSingleton<ILearningProgress>(progress);
        Services.AddSingleton<ILearningMaterial>(new FakeLearningMaterial().Topics(new TopicInfo(Topic, "Photosynthese", [])));
        Services.AddSingleton(new AnswerSync(progress));
        AddAuthorization().SetAuthorized("Lernfuchs");
        SetRendererInfo(new RendererInfo("WebAssembly", isInteractive: true));
        return Render<Home>();
    }

    private static CardInfo[] Due(int count) => [.. Enumerable.Range(1, count).Select(number =>
        new CardInfo(new Guid(number, 0, 0, new byte[8]), Topic, CardText.Own("Frage"), CardText.Own("Antwort"), CardOrigins.Own))];

    private static void AssertSays(IRenderedComponent<DueCards> page, string count, string? hint, string link, string href)
    {
        Assert.Equal("Fällige Karten", page.Find("h2").TextContent);
        Assert.Equal(count, page.Find(".due-cards-count").TextContent);
        Assert.Equal(hint, page.FindAll(".due-cards-hint").SingleOrDefault()?.TextContent);
        var step = Assert.Single(page.FindAll("a"));
        Assert.Equal((link, href), (step.TextContent, step.GetAttribute("href")));
    }

    private static string Status(IRenderedComponent<DueCards> page) => page.Find(".due-cards-status[role=status]").TextContent.Trim();
}