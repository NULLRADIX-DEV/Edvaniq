using Bunit;
using Bunit.TestDoubles;

using Edvaniq.Client.Core;
using Edvaniq.Client.UI.Feedback;
using Edvaniq.Client.UI.Pages;
using Edvaniq.Client.UI.Shell;

using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Client.UnitTests;

// #558: from a new goal to its first session, every render also stands for a reload at that step
public sealed class GoalStartPageTests : BunitContext
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

    private static readonly LearningGoalInfo Bio = new(
        Guid.NewGuid(), LearningGoalValues.FreeLearning, "Bio", null, null, null, "de", null, DateTime.UnixEpoch, InPlan: true, HasSessions: false);

    private static readonly DocumentInfo Script = new(
        Guid.NewGuid(), "Skript", DocumentStatus.Ready, DateTimeOffset.UnixEpoch, LearningGoalId: Bio.Id);

    private static readonly TopicInfo Cell = new(Guid.NewGuid(), "Zelle", [], Script.Id, LearningGoalId: Bio.Id);

    private static readonly PlanBlock Block = new(Cell.Id, 10, BlockKind.Learn, Id: Guid.NewGuid(), LearningGoalId: Bio.Id);

    private readonly FakeLearningGoals goals = new();
    private readonly FakeLearningMaterial material = new();
    private readonly FakeTodayPlan plan = new();
    private readonly FakeSelfAssessments ratings = new();
    private readonly FakeReturnSignal signal = new();

    public GoalStartPageTests()
    {
        Services.AddSingleton<ILearningGoals>(goals);
        Services.AddSingleton<ILearningMaterial>(material);
        Services.AddSingleton<ITodayPlan>(plan);
        Services.AddSingleton<IReturnSignal>(signal);
        Services.AddSingleton(new RetryTiming(
            TimeSpan.FromMilliseconds(10), TimeSpan.FromMilliseconds(10), TimeSpan.FromSeconds(1), TimeSpan.FromMinutes(1))
        { OfferWait = TimeSpan.FromMilliseconds(200) });
        Services.AddQuietProgress();
        JSInterop.Mode = JSRuntimeMode.Loose;
        Goal(Bio);
    }

    private BunitNavigationManager Navigation => Services.GetRequiredService<BunitNavigationManager>();

    // The outline is a way without material, which an exam doesn't have
    [Theory]
    [InlineData(LearningGoalValues.FreeLearning, true)]
    [InlineData(LearningGoalValues.ExamPreparation, false)]
    public void NewGoal_AsksForMaterial_WhichCanBeSkipped(string kind, bool outline)
    {
        Goal(Bio with { Kind = kind });
        plan.Answer(Today());

        var page = Open();

        Assert.Equal("Als Nächstes: Material hinzufügen", Said(page));
        Assert.False(page.Find("#material-add").HasAttribute("hidden"));
        Assert.Empty(page.FindAll("#material-goal, .learn-now"));
        var skip = page.Find(".state-actions a");
        Assert.Equal((GoalList.MaterialLaterHref, FeedbackTexts.Goal.MaterialSkip), (skip.GetAttribute("href"), skip.TextContent));
        Assert.Equal(outline ? [GoalOutline.PathOf(Bio.Id)] : [], page.FindAll(".goal-outline a").Select(link => link.GetAttribute("href")));
    }

    // What is sent goes into this goal, and the page goes on without a click until the session is there
    [Fact]
    public void Material_LeadsToTheSession_ByItself()
    {
        Services.AddSingleton<ISelfAssessments>(ratings);
        var running = Script with { Status = DocumentStatus.Analyzing, Step = DocumentSteps.Topics };
        material.Paste(CallOutcome<DocumentInfo>.Ok(running));
        plan.Answer(Today(PlanEmpty.NoTopics));
        var page = Open();
        page.Confirm();
        page.Find("#paste-text").Change("Die Zelle ist die kleinste Einheit des Lebens.");

        material.Documents(running);
        page.Find(".paste-form").Submit();

        Assert.Equal([Bio.Id], material.Goals);
        page.WaitForAssertion(() => Assert.Equal(FeedbackTexts.GoalStart.Preparing, Said(page)), Wait);

        ratings.With(new TopicRating(Cell.Id, null, false));
        material.Topics(Cell);
        material.Documents(running with { Step = DocumentSteps.Questions });
        page.WaitForAssertion(() => Assert.Equal("Als Nächstes: Themen einschätzen", Said(page)), Wait);
        Assert.Equal((SelfAssessment.PathOf(Bio.Id, fromStart: true), FeedbackTexts.GoalStart.Assessment), Main(page));

        plan.Answer(Today(null, Block));
        material.Documents(Script);
        page.WaitForAssertion(() => Assert.Equal(FeedbackTexts.GoalStart.Ready, Said(page)), Wait);
        Assert.Equal(($"lernen/{Block.Id:D}", FeedbackTexts.Plan.LearnNow), Main(page));
        Assert.Equal([SelfAssessment.PathOf(Bio.Id, fromStart: true), Topics.LinkTo(Bio.Id)], More(page));
        Assert.NotNull(page.Find("#paste-text"));
    }

    // Another goal's block first in the plan is not the first session of this one
    [Fact]
    public void Session_IsOneOfThisGoal()
    {
        material.Documents(Script).Topics(Cell);
        plan.Answer(Today(null, Block with { Id = Guid.NewGuid(), LearningGoalId = Guid.NewGuid() }, Block));

        var page = Open();

        Assert.Equal(($"lernen/{Block.Id:D}", FeedbackTexts.Plan.LearnNow), Main(page));
        Assert.Empty(page.FindAll("#paste-text"));
    }

    [Fact]
    public void NothingToday_SaysSo_AndLeadsToThePlan()
    {
        material.Documents(Script).Topics(Cell);
        plan.Answer(Today(null, Block with { LearningGoalId = Guid.NewGuid() }));

        var page = Open();

        Assert.Contains(FeedbackTexts.GoalStart.NotToday, page.Find(".goal-start-status").TextContent);
        Assert.Equal(("plan", FeedbackTexts.Plan.WeekLink), Main(page));
        Assert.Equal(1, plan.Calls);
    }

    [Fact]
    public void ExamToday_SaysWhy()
    {
        material.Documents(Script).Topics(Cell);
        plan.Answer(Today(PlanEmpty.ExamToday) with { Goals = [new PlanGoal(Bio.Id, Bio.Name, new DateOnly(2026, 12, 26), 0)] });

        Assert.Contains(FeedbackTexts.Plan.ExamDay, Open().Find(".goal-start-status").TextContent);
    }

    // The questions may never reach the plan, then the page says so instead of asking on
    [Fact]
    public async Task PlanWithoutTheQuestions_IsAskedForAWhile()
    {
        material.Documents(Script).Topics(Cell);
        plan.Answer(Today(PlanEmpty.QuestionsPending));

        var page = Open();

        Assert.Equal(FeedbackTexts.GoalStart.Preparing, Said(page));
        page.WaitForAssertion(() => Assert.Contains(FeedbackTexts.Plan.QuestionsPending, page.Find(".goal-start-status").TextContent), Wait);
        var calls = plan.Calls;
        await Task.Delay(100, Xunit.TestContext.Current.CancellationToken);
        Assert.Equal(calls, plan.Calls);
    }

    // After the first session the page is done, from a bookmark as well as on coming back to it
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AfterTheFirstSession_TheTopicsTakeOver(bool bookmark)
    {
        material.Documents(Script).Topics(Cell);
        plan.Answer(Today(null, Block));
        if (!bookmark)
        {
            var page = Open();
            Goal(Bio with { HasSessions = true });
            signal.Return();
            page.WaitForAssertion(() => Assert.EndsWith(Topics.LinkTo(Bio.Id), Navigation.Uri, StringComparison.Ordinal), Wait);
        }
        else
        {
            Goal(Bio with { HasSessions = true });
            Assert.Empty(Open().FindAll(".learn-now"));
        }

        Assert.EndsWith(Topics.LinkTo(Bio.Id), Navigation.Uri, StringComparison.Ordinal);
        Assert.True(Navigation.History.First().Options.ReplaceHistoryEntry);
    }

    [Theory]
    [InlineData(LearningGoalValues.Completed, FeedbackTexts.GoalStart.Completed)]
    [InlineData(LearningGoalValues.NeedsDecision, FeedbackTexts.Plan.ExamOver)]
    public void ClosedGoal_OffersNoSession(string status, string said)
    {
        Goal(Bio with { Status = status });
        material.Documents(Script).Topics(Cell);
        plan.Answer(Today(null, Block));

        var page = Open();

        Assert.Contains(said, page.Find(".goal-start-status").TextContent);
        Assert.Empty(page.FindAll(".learn-now, #paste-text"));
        Assert.Equal("lernziele", page.Find(".state-actions a").GetAttribute("href"));
    }

    [Fact]
    public void DeletedGoal_SaysSo()
    {
        Goal(new CallOutcome<LearningGoalInfo>(CallResult.NotFound));

        var page = Open();

        Assert.Contains(FeedbackTexts.GoalEdit.Gone, page.Find(".goal-start-status").TextContent);
        Assert.Equal("lernziele", page.Find(".state-actions a").GetAttribute("href"));
    }

    // Without LearningEngine only the rating goes missing
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void NoRatings_NeverBlockTheSession(bool failing)
    {
        if (failing)
        {
            ratings.Ratings = CallOutcome<IReadOnlyList<TopicRating>>.Failed();
            Services.AddSingleton<ISelfAssessments>(ratings);
        }

        material.Documents(Script).Topics(Cell);
        plan.Answer(Today(null, Block));

        var page = Open();

        Assert.Equal(FeedbackTexts.GoalStart.Ready, Said(page));
        Assert.DoesNotContain(FeedbackTexts.GoalStart.Voluntary, page.Find(".goal-start-more").TextContent);
    }

    // Back from a skipped rating it is only offered, no longer the next step
    [Fact]
    public void SkippedRating_StaysVoluntary()
    {
        Services.AddSingleton<ISelfAssessments>(ratings.With(new TopicRating(Cell.Id, null, false)));
        material.Documents(Script with { Status = DocumentStatus.Analyzing, Step = DocumentSteps.Questions }).Topics(Cell);
        plan.Answer(Today(PlanEmpty.QuestionsPending));
        Assert.Equal(GoalStartPage.PathOf(Bio.Id, assessmentSeen: true), SelfAssessment.NextOf(Bio.Id, fromDirectory: false, fromStart: true));

        Navigation.NavigateTo(GoalStartPage.PathOf(Bio.Id, assessmentSeen: true));
        var page = Open();

        Assert.Equal(FeedbackTexts.GoalStart.Preparing, Said(page));
        Assert.Contains(FeedbackTexts.GoalStart.Voluntary, page.Find(".goal-start-more").TextContent);
    }

    // On a reload the material is not in the way, one line says what goes on
    [Fact]
    public void RatingWhileTheQuestionsCome_SaysSo()
    {
        Services.AddSingleton<ISelfAssessments>(ratings.With(new TopicRating(Cell.Id, null, false)));
        material.Documents(Script with { Status = DocumentStatus.Analyzing, Step = DocumentSteps.Questions }).Topics(Cell);
        plan.Answer(Today(PlanEmpty.QuestionsPending));

        var page = Open();

        Assert.Equal("Als Nächstes: Themen einschätzen", Said(page));
        Assert.Contains(FeedbackTexts.Material.QuestionsHint, page.Find(".goal-start-status").TextContent);
        Assert.Empty(page.FindAll("#paste-text"));
    }

    // The questions are there and the plan isn't yet, so the short test fills the gap
    [Fact]
    public void ShortTest_IsTheStep_UntilTheSessionIsThere()
    {
        var placement = Placement(PlacementStatus.Available);
        material.Documents(Script).Topics(Cell);
        plan.Answer(Today(PlanEmpty.QuestionsPending));

        var page = Open();

        Assert.Equal("Als Nächstes: Kurztest machen", Said(page));
        Assert.Equal((PlacementTest.PathOf(Bio.Id, fromStart: true), FeedbackTexts.Placement.Take), Main(page));
        Assert.Equal([Topics.LinkTo(Bio.Id)], More(page));

        plan.Answer(Today(null, Block));
        page.WaitForAssertion(() => Assert.Equal(FeedbackTexts.GoalStart.Ready, Said(page)), Wait);
        Assert.Equal([PlacementTest.PathOf(Bio.Id, fromStart: true), Topics.LinkTo(Bio.Id)], More(page));
        Assert.All(placement.Calls, call => Assert.Equal("find", call));
    }

    // Put off, it is only offered. The rating before it doesn't come up again either.
    [Fact]
    public void ShortTestPutOff_StaysVoluntary()
    {
        Placement(PlacementStatus.Started);
        Services.AddSingleton<ISelfAssessments>(ratings.With(new TopicRating(Cell.Id, null, false)));
        material.Documents(Script).Topics(Cell);
        plan.Answer(Today(null, Block with { LearningGoalId = Guid.NewGuid() }));
        Navigation.NavigateTo(GoalStartPage.PathOf(Bio.Id, placementSeen: true));

        var page = Open();

        Assert.Contains(FeedbackTexts.GoalStart.NotToday, page.Find(".goal-start-status").TextContent);
        Assert.Equal(
            [SelfAssessment.PathOf(Bio.Id, fromStart: true), PlacementTest.PathOf(Bio.Id, fromStart: true), Topics.LinkTo(Bio.Id)],
            More(page));
    }

    // Down, slow or done: the step is left out and holds up nothing
    [Theory]
    [InlineData(null, false)]
    [InlineData(null, true)]
    [InlineData(PlacementStatus.Unavailable, false)]
    [InlineData(PlacementStatus.Finished, false)]
    public void NoShortTest_LeavesTheStepOut(PlacementStatus? status, bool hanging)
    {
        var placement = Placement(status);
        placement.FindGate = hanging ? new TaskCompletionSource() : null;
        material.Documents(Script).Topics(Cell);
        plan.Answer(Today(null, Block));

        var page = Open();

        page.WaitForAssertion(() => Assert.Equal(FeedbackTexts.GoalStart.Ready, Said(page)), Wait);
        Assert.Equal([Topics.LinkTo(Bio.Id)], More(page));
    }

    [Fact]
    public void FailedAnalysis_ShowsTheReason_AndTheRetry()
    {
        material.Documents(Script with { Status = DocumentStatus.Failed, FailureReason = "Die Datei ließ sich nicht lesen." });
        plan.Answer(Today(PlanEmpty.NoTopics));

        var page = Open();

        Assert.Equal("Als Nächstes: Material hinzufügen", Said(page));
        Assert.Contains("Die Datei ließ sich nicht lesen.", page.Find(".material-failed").TextContent);
        Assert.Contains(page.FindAll(".state-actions button"), button => button.TextContent == FeedbackTexts.Retry.Button);
    }

    // A plan out of reach is no empty plan
    [Fact]
    public void PlanFailing_SaysSo_AndTheRetryGoesOn()
    {
        material.Documents(Script).Topics(Cell);
        plan.Answer(CallOutcome<TodayPlan>.Failed("4bf92f3577b34da6a3ce929d0e0e4736")).Answer(Today(null, Block));

        var page = Open();
        Assert.Contains(FeedbackTexts.GoalStart.LoadFailed, page.Find(".goal-start-status .connection-problem").TextContent);

        page.Find(".state-actions button").Click();

        page.WaitForAssertion(() => Assert.Equal(FeedbackTexts.GoalStart.Ready, Said(page)), Wait);
    }

    [Fact]
    public void ContentFailing_StillLeadsToTheSession()
    {
        material.Documents(CallOutcome<IReadOnlyList<DocumentInfo>>.Failed());
        plan.Answer(Today(null, Block));

        Assert.Equal(FeedbackTexts.GoalStart.Ready, Said(Open()));
    }

    private FakePlacementQuiz Placement(PlacementStatus? status)
    {
        var placement = new FakePlacementQuiz();
        placement.Found.Enqueue(status is { } known ? CallOutcome<PlacementQuiz>.Ok(new(known, [])) : CallOutcome<PlacementQuiz>.Failed());
        Services.AddSingleton<IPlacementQuiz>(placement);
        return placement;
    }

    private static TodayPlan Today(PlanEmpty? empty = null, params PlanBlock[] blocks) =>
        new(new DateOnly(2026, 12, 26), blocks, empty, true, [], []);

    private void Goal(LearningGoalInfo goal) => Goal(CallOutcome<LearningGoalInfo>.Ok(goal));

    private void Goal(CallOutcome<LearningGoalInfo> outcome)
    {
        goals.Loads.Clear();
        goals.Loads.Enqueue(outcome);
    }

    private IRenderedComponent<GoalStartPage> Open()
    {
        SetRendererInfo(new RendererInfo("WebAssembly", isInteractive: true));
        return Render<GoalStartPage>(parameters => parameters.Add(page => page.Id, Bio.Id));
    }

    private static string Said(IRenderedComponent<GoalStartPage> page) => page.Find(".goal-start-step").TextContent;

    private static IEnumerable<string?> More(IRenderedComponent<GoalStartPage> page) =>
        page.FindAll(".goal-start-more a").Select(link => link.GetAttribute("href"));

    private static (string? Href, string Text) Main(IRenderedComponent<GoalStartPage> page)
    {
        var link = page.Find(".learn-now a");
        return (link.GetAttribute("href"), link.TextContent);
    }
}