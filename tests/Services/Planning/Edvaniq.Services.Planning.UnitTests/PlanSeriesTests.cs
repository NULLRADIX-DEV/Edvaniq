using Edvaniq.Services.Planning.Domain;

namespace Edvaniq.Services.Planning.UnitTests;

// #465: many days in a row, some of them missed
public class PlanSeriesTests
{
    private const int Minutes = 45;

    private static readonly DateTime Start = new(2026, 11, 16, 10, 0, 0, DateTimeKind.Utc);

    private PlanWorld world = new() { Default = DailyBudget.Uniform(Minutes) };

    [Theory]
    [InlineData("", false)]
    [InlineData("0", false)]
    [InlineData("2 3 4 8", false)]
    [InlineData("5 6 9 10 11 14", false)]
    [InlineData("", true)]
    [InlineData("0", true)]
    [InlineData("2 3 4 8", true)]
    [InlineData("5 6 9 10 11 14", true)]
    public async Task TwoGoals_WithMissedDays_KeepOrderAndBudget_UntilTheLastExam(string missed, bool forgets)
    {
        world = new() { Default = DailyBudget.Uniform(Minutes), Forgets = forgets };
        var skipped = missed.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToHashSet();
        var near = world.AddGoal("Mathe", DayOf(10));
        var far = world.AddGoal("Bio", DayOf(20));
        foreach (var goal in new[] { near, far })
        {
            world.AddTopic(goal, 20, TopicState.Weakness);
            world.AddTopic(goal, 60, TopicState.Building);
            world.AddTopic(goal, 90, TopicState.Secure);
            world.AddTopic(goal, 50, TopicState.New);
            world.AddTopic(goal, 50, TopicState.New);
        }

        for (var day = 0; day <= 20; day++)
        {
            world.Now = Start.AddDays(day);
            var blocks = await OpenDayAsync();

            Assert.Equal(day < 20 ? Minutes : 0, blocks.Sum(block => block.Block.Minutes));
            Assert.Equal(day < 10, blocks.Any(block => block.LearningGoalId == near));
            Assert.Equal(day < 20, blocks.Any(block => block.LearningGoalId == far));
            await AssertNothingToCatchUpAsync(blocks);
            EndDay(skipped.Contains(day) ? [] : blocks);
        }

        Assert.DoesNotContain(world.Standings!.Values, standing => standing.State == TopicState.New);
    }

    // no exam, so no last day and no final phase
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WithoutExam_TheWeekMovesOn_AndNewTopicsStillCome(bool forgets)
    {
        world = new() { Default = DailyBudget.Uniform(Minutes), Forgets = forgets };
        var goal = world.AddGoal("Frei");
        for (var topic = 0; topic < 4; topic++)
        {
            world.AddTopic(goal, 50, TopicState.New);
        }

        for (var day = 0; day < 28; day++)
        {
            world.Now = Start.AddDays(day);
            var added = day == 20 ? world.AddTopic(goal, 50, TopicState.New) : (Guid?)null;
            var blocks = await OpenDayAsync();
            var week = await world.Plans().WeekAsync(TestContext.Current.CancellationToken);

            Assert.Equal(Enumerable.Range(day, StudyPlanner.RollingDays).Select(DayOf), week.Days.Select(entry => entry.StudyDay));
            Assert.All(week.Days, entry => Assert.Equal(Minutes, entry.Blocks.Sum(block => block.Block.Minutes)));
            Assert.True(added is null || week.Days.Take(forgets ? 1 : 3).Any(entry => entry.Blocks.Any(block => block.Block.TopicId == added)), "The new topic waits.");
            await AssertNothingToCatchUpAsync(blocks);
            EndDay(day is 3 or 11 or 12 or 13 ? [] : blocks);
        }

        Assert.DoesNotContain(world.Standings!.Values, standing => standing.State == TopicState.New);
    }

    // the day as it opens, in the order of the rule
    private async Task<IReadOnlyList<DayBlock>> OpenDayAsync()
    {
        var blocks = (await world.Plans().TodayAsync(TestContext.Current.CancellationToken)).Blocks;

        Assert.All(blocks, block => Assert.False(block.Done));
        Assert.Equal(blocks.Select(StageOf).Order(), blocks.Select(StageOf));
        return blocks;
    }

    // against someone without any past, only the topic of a review may differ
    private async Task AssertNothingToCatchUpAsync(IReadOnlyList<DayBlock> blocks)
    {
        // a kept day stays anyway
        if (!world.Forgets)
        {
            return;
        }

        var (done, pasts) = (world.Done.ToList(), world.Pasts.ToList());
        world.Done.Clear();
        world.Pasts.Clear();
        var fresh = (await world.Plans().TodayAsync(TestContext.Current.CancellationToken)).Blocks;
        world.Done.AddRange(done);
        pasts.ForEach(entry => world.Pasts.Add(entry.Key, entry.Value));

        Assert.Equal(Learn(fresh), Learn(blocks));
        Assert.Equal(Reviews(fresh), Reviews(blocks));

        static IEnumerable<DayBlock> Learn(IEnumerable<DayBlock> day) => day.Where(block => block.Block.Kind == BlockKind.Learn);
        static IEnumerable<(Guid, int)> Reviews(IEnumerable<DayBlock> day) =>
            day.Where(block => block.Block.Kind == BlockKind.Review).Select(block => (block.LearningGoalId, block.Block.Minutes));
    }

    // learned topics get better, all others fade
    private void EndDay(IReadOnlyList<DayBlock> learned)
    {
        foreach (var block in learned)
        {
            world.Finish(block);
        }

        var gains = learned.ToLookup(block => block.Block.TopicId, block => block.Block.Kind == BlockKind.Review ? 3 : 8);
        foreach (var (topic, standing) in world.Standings!.ToList())
        {
            if (standing.State != TopicState.New || gains.Contains(topic))
            {
                var mastery = Math.Clamp(standing.Mastery + (gains.Contains(topic) ? gains[topic].Sum() : -2), 0, 95);
                world.Standings![topic] = new(mastery, mastery < 50 ? TopicState.Weakness : mastery < 80 ? TopicState.Building : TopicState.Secure);
            }
        }
    }

    private int StageOf(DayBlock block) =>
        block.Block.Kind == BlockKind.Review ? 0
        : world.Standings![block.Block.TopicId].State switch { TopicState.Weakness => 1, TopicState.New => 2, _ => 3 };

    private static DateOnly DayOf(int day) => DateOnly.FromDateTime(Start).AddDays(day);
}