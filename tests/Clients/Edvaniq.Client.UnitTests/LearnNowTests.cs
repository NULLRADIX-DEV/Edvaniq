using Bunit;

using Edvaniq.Client.Core;
using Edvaniq.Client.UI.Feedback;
using Edvaniq.Client.UI.Pages;

using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Client.UnitTests;

// #409: the main button on Home, its three cases from A62 and none everywhere else
public sealed class LearnNowTests : BunitContext
{
    private static readonly DateOnly Today = new(2026, 11, 11);
    private static readonly Guid Photosynthesis = Guid.Parse("5f0c4a3e-1b2d-4c5e-8f9a-0b1c2d3e4f50");
    private static readonly Guid Respiration = Guid.Parse("7b2c3d4e-5f6a-4b7c-9d8e-0f1a2b3c4d5e");
    private static readonly Guid Untouched = Guid.Parse("3c4d5e6f-7a8b-4c9d-8e0f-1a2b3c4d5e01");
    private static readonly Guid Started = Guid.Parse("3c4d5e6f-7a8b-4c9d-8e0f-1a2b3c4d5e02");

    private static readonly TopicInfo[] Topics =
    [
        new(Photosynthesis, "Photosynthese", []),
        new(Respiration, "Zellatmung", []),
    ];

    public LearnNowTests()
    {
        Services.AddQuietAnswerSync();
        Services.AddSingleton<IReturnSignal>(new FakeReturnSignal());
    }

    // A61: Planning picks the block, not the list order. The plan can't tell a started one, so no Weiterlernen
    [Fact]
    public void OpenBlock_LeadsIntoTheBlockPlanningNames()
    {
        var page = Render(new FakeTodayPlan().Answer(Plan(DailyGoal.Open, nextBlockId: Started)));

        var button = MainButton(page);
        Assert.Equal($"lernen/{Started:D}", button.GetAttribute("href"));
        Assert.StartsWith(FeedbackTexts.Plan.LearnNow, button.TextContent, StringComparison.Ordinal);
        Assert.Equal(" zu „Zellatmung“", button.QuerySelector(".visually-hidden")!.TextContent);
        Assert.Contains("button", button.ClassList);
        Assert.Single(page.FindAll(".learn-now"));
    }

    // The button is the first way into learning on the page, before the list of blocks.
    [Fact]
    public void OpenBlock_ComesBeforeTheBlocks()
    {
        var page = Render(new FakeTodayPlan().Answer(Plan(DailyGoal.Open, nextBlockId: Untouched)));

        var links = page.FindAll("a").Select(link => link.GetAttribute("href")).ToList();
        Assert.Equal($"lernen/{Untouched:D}", links[0]);
    }

    // A62: with every block done the button starts a bonus review, after the goal reached.
    [Fact]
    public void DonePlan_StartsABonusReview()
    {
        var page = Render(new FakeTodayPlan().Answer(Plan(DailyGoal.Reached, nextBlockId: null, done: true)));

        var button = MainButton(page);
        Assert.Equal("lernen/bonus", button.GetAttribute("href"));
        Assert.Equal(FeedbackTexts.Plan.StartBonus, button.TextContent);
        Assert.NotNull(page.Find(".plan-goal-reached + .learn-now"));
    }

    // A62: without a goal the button leads into the wizard, and there is no second link next to it.
    [Fact]
    public void NoGoal_LeadsIntoTheWizard()
    {
        var page = Render(new FakeTodayPlan().Answer(Empty(PlanEmpty.NoTopics)), goals: new FakeLearningGoals());

        var button = MainButton(page);
        Assert.Equal("lernziele/neu", button.GetAttribute("href"));
        Assert.Equal(FeedbackTexts.Plan.NoGoalLink, button.TextContent);
        Assert.Single(page.FindAll(".plan a"));
    }

    // Nothing to start: no topics or questions yet, all topics sit, the plan not there or failed.
    [Theory]
    [InlineData(PlanEmpty.NoTopics)]
    [InlineData(PlanEmpty.QuestionsPending)]
    [InlineData(PlanEmpty.AllMastered)]
    public void EmptyPlanWithAGoal_HasNoMainButton(PlanEmpty reason)
    {
        var page = Render(new FakeTodayPlan().Answer(Empty(reason)));

        Assert.Empty(page.FindAll(".learn-now"));
        Assert.NotNull(page.Find(".state-actions a"));
    }

    [Fact]
    public void FailedPlan_HasNoMainButton()
    {
        var page = Render(new FakeTodayPlan().Answer(CallOutcome<TodayPlan>.Failed()));

        Assert.Empty(page.FindAll(".learn-now"));
    }

    [Fact]
    public void LoadingPlan_HasNoMainButton()
    {
        var plans = new FakeTodayPlan { Gate = new TaskCompletionSource() }.Answer(Plan(DailyGoal.Open, nextBlockId: Untouched));
        var page = Render(plans);

        Assert.Empty(page.FindAll(".learn-now"));
    }

    // The same decision for the closing screen of #405
    [Fact]
    public void Step_FollowsTheOrderOfTheCases()
    {
        var open = Plan(DailyGoal.Open, nextBlockId: Untouched);
        var reached = Plan(DailyGoal.Reached, nextBlockId: null, done: true);

        Assert.Equal(LearnNowStep.Wizard, LearnNowStep.Of(open, noGoal: true));
        Assert.Equal(new LearnNowStep(LearnNowKind.Block, Untouched), LearnNowStep.Of(open, noGoal: false));
        Assert.Equal(LearnNowStep.Bonus, LearnNowStep.Of(reached, noGoal: false));
        Assert.Equal(LearnNowStep.None, LearnNowStep.Of(Empty(PlanEmpty.AllMastered), noGoal: false));
        Assert.Equal(LearnNowStep.None, LearnNowStep.Of(Plan(DailyGoal.Open, nextBlockId: null), noGoal: false));
    }

    private static AngleSharp.Dom.IElement MainButton(IRenderedComponent<TodayPlanView> page)
    {
        var button = page.Find(".learn-now a.learn-now-button");
        Assert.Single(page.FindAll(".learn-now-button"));
        return button;
    }

    private IRenderedComponent<TodayPlanView> Render(FakeTodayPlan plans, FakeLearningGoals? goals = null)
    {
        Services.AddSingleton<ITodayPlan>(plans);
        Services.AddSingleton<ILearningMaterial>(new FakeLearningMaterial().Topics(Topics));
        Services.AddSingleton<ILearningGoals>(goals ?? FakeLearningGoals.WithOne());
        SetRendererInfo(new RendererInfo("WebAssembly", isInteractive: true));
        return Render<TodayPlanView>();
    }

    private static TodayPlan Plan(DailyGoal goal, Guid? nextBlockId, bool done = false) => new(
        Today,
        [
            new PlanBlock(Photosynthesis, 10, BlockKind.Learn, Done: done, Id: Untouched),
            new PlanBlock(Respiration, 20, BlockKind.Learn, Done: done, Id: Started),
        ],
        Empty: null,
        MasteryAvailable: true,
        [],
        [],
        DailyGoal: goal,
        NextBlockId: nextBlockId);

    private static TodayPlan Empty(PlanEmpty reason) => new(Today, [], reason, MasteryAvailable: true, [], []);
}