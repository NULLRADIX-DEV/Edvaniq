using Edvaniq.Services.Planning.Application;
using Edvaniq.Services.Planning.Domain;

namespace Edvaniq.Services.Planning.UnitTests;

// #466: nothing an outage changes stays, and what was kept doesn't change
public class OutageTests
{
    private static readonly DateOnly Today = new(2026, 11, 16);

    private readonly PlanWorld world = new();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WithoutLearningEngine_AndNothingKept_TheNextBlockComesInMaterialOrder_AndTheWeekReturns(bool exam)
    {
        var goal = world.AddGoal("Bio", exam ? Today.AddDays(12) : null);
        var first = world.AddTopic(goal, 70);
        world.AddTopic(goal, 60);
        var weakest = world.AddTopic(goal, 10, TopicState.Weakness);
        var before = await WeekAsync();
        var (standings, kept) = (world.Standings, world.Kept);

        world.Standings = null;
        world.Kept = KeptPlan.None;
        var during = (await WeekAsync()).Today;
        var next = during.Blocks.Single(block => block.Id == during.NextBlockId);
        var stored = world.Kept;
        world.Standings = standings;
        var after = await WeekAsync();
        world.Kept = kept;
        world.Started.Add(new StartedBlock(next.Id, next.LearningGoalId, next.Block));
        var started = await WeekAsync();

        Assert.Equal((true, false), (before.Today.MasteryAvailable, during.MasteryAvailable));
        Assert.Equal(weakest, before.Today.Blocks.First(block => block.Block.Kind == BlockKind.Learn).Block.TopicId);
        Assert.Equal(first, next.Block.TopicId);
        Assert.Equal(KeptPlan.None, stored);
        Assert.Equal(before.Days.SelectMany(day => day.Blocks), after.Days.SelectMany(day => day.Blocks));
        Assert.Contains(started.Today.Blocks, block => block.Id == next.Id);
        Assert.Equal(before.Days[1].Blocks, started.Days[1].Blocks);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task KeptDays_StayDuringAnOutage_AndNothingIsStored(bool learningEngine)
    {
        var goal = world.AddGoal("Bio");
        world.AddTopic(goal, 70);
        world.AddTopic(goal, 10, TopicState.Weakness);
        var before = await WeekAsync();
        var (kept, stores) = (world.Kept, world.Stores);
        world.Standings = learningEngine ? null : world.Standings;
        world.Ready = learningEngine ? world.Ready : null;

        var during = await WeekAsync();
        world.Default = DailyBudget.Uniform(60);
        await WeekAsync();

        Assert.Equal(before.Days.Take(2).SelectMany(day => day.Blocks), during.Days.Take(2).SelectMany(day => day.Blocks));
        Assert.Equal((kept, stores), (world.Kept, world.Stores));
    }

    private Task<WeekPlanResult> WeekAsync() => world.Plans().WeekAsync(TestContext.Current.CancellationToken);
}