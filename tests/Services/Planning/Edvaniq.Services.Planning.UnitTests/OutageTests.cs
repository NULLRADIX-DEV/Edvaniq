using Edvaniq.Services.Planning.Application;
using Edvaniq.Services.Planning.Domain;

namespace Edvaniq.Services.Planning.UnitTests;

// #466: an outage changes the plan while it lasts, nothing of it stays
public class OutageTests
{
    private static readonly DateOnly Today = new(2026, 11, 16);

    private readonly PlanWorld world = new();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WithoutLearningEngine_TheNextBlockComesInMaterialOrder_AndTheWeekReturns(bool exam)
    {
        var goal = world.AddGoal("Bio", exam ? Today.AddDays(12) : null);
        var first = world.AddTopic(goal, 70);
        world.AddTopic(goal, 60);
        var weakest = world.AddTopic(goal, 10, TopicState.Weakness);
        var before = await WeekAsync();
        var standings = world.Standings;

        world.Standings = null;
        var during = (await WeekAsync()).Today;
        var next = during.Blocks.Single(block => block.Id == during.NextBlockId);
        world.Started.Add(new StartedBlock(next.Id, next.LearningGoalId, next.Block));
        world.Standings = standings;

        Assert.Equal((true, false), (before.Today.MasteryAvailable, during.MasteryAvailable));
        Assert.Equal(weakest, before.Today.Blocks.First(block => block.Block.Kind == BlockKind.Learn).Block.TopicId);
        Assert.Equal(first, next.Block.TopicId);
        Assert.Equal(DaysAhead(before), DaysAhead(await WeekAsync()));
    }

    private Task<WeekPlanResult> WeekAsync() => world.Plans().WeekAsync(TestContext.Current.CancellationToken);

    private static IEnumerable<(DateOnly, DayBlock)> DaysAhead(WeekPlanResult week) =>
        week.Days.Skip(1).SelectMany(day => day.Blocks.Select(block => (day.StudyDay, block)));
}