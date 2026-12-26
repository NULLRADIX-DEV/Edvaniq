using Edvaniq.Client.Core;

namespace Edvaniq.Client.UnitTests;

// #558: the next step on the way to the first session, read off what the services say
public sealed class GoalStartTests
{
    private static readonly Guid Goal = Guid.NewGuid();
    private static readonly Guid Block = Guid.NewGuid();

    // Everything there, nothing rated, no session yet
    private static readonly GoalStartState Ready = new() { HasMaterial = true, Topics = 3, Unrated = 3, PlacementOffered = true, BlockId = Block };

    [Fact]
    public void NewGoal_NeedsMaterial_AlsoWithTopicsOfItsOwn()
    {
        Assert.Equal(GoalStartStep.Material, GoalStart.StepOf(new()));
        Assert.Equal(GoalStartStep.Material, GoalStart.StepOf(new() { Topics = 2, Unrated = 2 }));
    }

    [Fact]
    public void WhileTheAnalysisRuns_TheTopicsCanBeRated_AsSoonAsTheyAreThere()
    {
        var running = new GoalStartState { HasMaterial = true, Analyzing = true };

        Assert.Equal(GoalStartStep.Analysis, GoalStart.StepOf(running));
        Assert.Equal(GoalStartStep.Assessment, GoalStart.StepOf(running with { Topics = 3, Unrated = 3 }));
        Assert.Equal(GoalStartStep.Analysis, GoalStart.StepOf(running with { Topics = 3 }));
    }

    [Fact]
    public void ShortTest_ComesAfterTheRating_OnlyWhenOffered()
    {
        var rated = Ready with { Unrated = 0, BlockId = null };

        Assert.Equal(GoalStartStep.Placement, GoalStart.StepOf(rated));
        Assert.Equal(GoalStartStep.NotToday, GoalStart.StepOf(rated with { PlacementOffered = false }));
        Assert.Equal(GoalStartStep.NotToday, GoalStart.StepOf(rated with { PlacementSeen = true }));
    }

    [Fact]
    public void Session_NeverWaitsForAVoluntaryStep()
    {
        Assert.Equal(GoalStartStep.Session, GoalStart.StepOf(Ready));
        Assert.Equal(GoalStartStep.Session, GoalStart.StepOf(Ready with { Analyzing = true }));
        Assert.Equal(GoalStartStep.Session, GoalStart.StepOf(new() { BlockId = Block }));
    }

    [Fact]
    public void MaterialWithoutATopic_NeedsAnotherOne() =>
        Assert.Equal(GoalStartStep.Material, GoalStart.StepOf(new() { HasMaterial = true }));

    [Fact]
    public void AfterTheFirstSession_TheWayIsOver() =>
        Assert.Equal(GoalStartStep.Over, GoalStart.StepOf(Ready with { HasSessions = true }));

    [Fact]
    public void ClosedGoal_LeadsToNoSession() =>
        Assert.Equal(GoalStartStep.Closed, GoalStart.StepOf(Ready with { Closed = true }));

    [Fact]
    public void Block_IsTheFirstOpenOne_OfThisGoal()
    {
        var other = Entry(Guid.NewGuid());
        var done = Entry(Goal) with { Done = true };
        var withoutId = Entry(Goal) with { Id = null };
        var first = Entry(Goal);

        Assert.Equal(first.Id, GoalStart.BlockOf(Plan(other, done, withoutId, first, Entry(Goal)), Goal));
        Assert.Null(GoalStart.BlockOf(Plan(other, done, withoutId), Goal));
    }

    private static PlanBlock Entry(Guid goal) => new(Guid.NewGuid(), 10, BlockKind.Learn, Id: Guid.NewGuid(), LearningGoalId: goal);

    private static TodayPlan Plan(params PlanBlock[] blocks) => new(new DateOnly(2026, 12, 26), blocks, null, true, [], []);
}