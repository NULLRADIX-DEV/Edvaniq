using Edvaniq.Services.Planning.Application;
using Edvaniq.Services.Planning.Domain;

namespace Edvaniq.Services.Planning.UnitTests;

// #526: after a missed day the open blocks of today and tomorrow are chosen once more
public class MissedDaysTests
{
    private const int Minutes = 45;

    private static readonly DateOnly Start = new(2026, 11, 16);

    private readonly PlanWorld world = new() { Default = DailyBudget.Uniform(Minutes) };

    [Fact]
    public async Task YesterdayMissed_TodayIsPlannedAgain()
    {
        var topics = await LookedInYesterdayAsync();
        var shown = world.Kept.Days[1].Blocks.Select(block => block.Id);
        TurnMastery(topics);
        var fresh = await FreshAsync();

        var week = await WeekAsync();

        Assert.NotEqual(shown, week.Today.Blocks.Select(block => block.Id));
        AssertSame(fresh, week);
    }

    [Theory]
    [InlineData("done")]
    [InlineData("begun")]
    [InlineData("nothing planned")]
    public async Task NotMissed_TodayComesAsItWasShown(string yesterday)
    {
        var topics = await LookedInYesterdayAsync();
        switch (yesterday)
        {
            case "done":
                var block = world.Kept.Days[0].Blocks[0];
                world.Done.Add(DoneBlock.Create(block.Id, PlanWorld.Owner, block.LearningGoalId, Start.AddDays(1), block.Block, world.Now));
                break;
            case "begun":
                world.Begun.Add(Start.AddDays(1));
                break;
            default:
                KeepOfYesterday(_ => false);
                break;
        }

        await AssertStaysAsShownAsync(topics);
    }

    [Fact]
    public async Task FirstDayOfAGoal_IsNeverMissed()
    {
        var topics = AddGoal(exam: 14).Topics;
        await WeekAsync();
        world.Now = world.Now.AddDays(1);

        await AssertStaysAsShownAsync(topics);
    }

    [Fact]
    public async Task OnlyBlocksOfAGoalWithItsExamToday_MissNothing()
    {
        var over = AddGoal(exam: 2).Goal;
        var topics = await LookedInYesterdayAsync();
        KeepOfYesterday(block => block.LearningGoalId == over);
        Assert.NotEmpty(world.Kept.Days[0].Blocks);

        await AssertStaysAsShownAsync(topics);
    }

    [Fact]
    public async Task AfterThat_BothDaysStayAgain()
    {
        var topics = await LookedInYesterdayAsync();
        TurnMastery(topics);
        var before = await WeekAsync();
        var stores = world.Stores;

        AssertSame(before, await WeekAsync());
        Assert.Equal(stores, world.Stores);
        world.Standings![topics[1]] = new(5, TopicState.Weakness);
        world.Standings![topics[3]] = new(95, TopicState.Secure);
        var after = await WeekAsync();

        Assert.Equal(before.Days.Take(2).SelectMany(day => day.Blocks), after.Days.Take(2).SelectMany(day => day.Blocks));
    }

    [Fact]
    public async Task WithoutMastery_TheOldPlanStays_AndTheNextCallCatchesUp()
    {
        var topics = await LookedInYesterdayAsync();
        TurnMastery(topics);
        var shown = world.Kept.Days[1].Blocks.Select(block => block.Id);
        var fresh = await FreshAsync();
        var standings = world.Standings;

        world.Standings = null;
        Assert.Equal(shown, (await WeekAsync()).Today.Blocks.Select(block => block.Id));
        world.Standings = standings;

        AssertSame(fresh, await WeekAsync());
    }

    [Fact]
    public async Task BegunBlock_StaysWhenTheRestIsPlannedAgain()
    {
        var topics = await LookedInYesterdayAsync();
        TurnMastery(topics);
        var fresh = (await FreshAsync()).Today.Blocks.Select(block => block.Id).ToHashSet();
        var begun = world.Kept.Days[1].Blocks.First(block => block.Block.Kind == BlockKind.Learn && !fresh.Contains(block.Id));
        world.Started.Add(new StartedBlock(begun.Id, begun.LearningGoalId, begun.Block));

        var today = (await WeekAsync()).Today.Blocks;

        Assert.Equal(begun.Block, today.Single(block => block.Id == begun.Id).Block);
        Assert.InRange(today.Sum(block => block.Block.Minutes), 1, Minutes);
    }

    // 04:00 in Berlin is 03:00 UTC in November
    [Theory]
    [InlineData(2, 59, false)]
    [InlineData(3, 0, true)]
    public async Task ADayIsMissed_FromFourInTheMorning(int hour, int minute, bool missed)
    {
        var topics = await LookedInYesterdayAsync();
        var yesterday = world.Kept.Days[0].Blocks.Select(block => block.Id);
        TurnMastery(topics);
        world.Now = world.Now.Date.AddHours(hour).AddMinutes(minute);

        var week = await WeekAsync();

        Assert.Equal(!missed, yesterday.SequenceEqual(week.Today.Blocks.Select(block => block.Id)));
        Assert.Equal(Start.AddDays(missed ? 2 : 1), week.Days[0].StudyDay);
    }

    [Fact]
    public async Task TwoRequestsAtOnce_ShowTheSamePlan()
    {
        TurnMastery(await LookedInYesterdayAsync());
        var stores = world.Stores;
        WeekPlanResult? other = null;
        world.BeforeStoring = () => other = WeekAsync().GetAwaiter().GetResult();

        var week = await WeekAsync();

        AssertSame(other!, week);
        Assert.Equal(stores + 1, world.Stores);
    }

    public static TheoryData<int, bool, int?, int> Breaks()
    {
        var breaks = new TheoryData<int, bool, int?, int>();
        foreach (var missed in new[] { 1, 3, 7 })
        {
            foreach (var exam in new int?[] { null, missed + 4, 30 })
            {
                foreach (var goals in new[] { 1, 2 })
                {
                    breaks.Add(missed, false, exam, goals);
                    breaks.Add(missed, true, exam, goals);
                }
            }
        }

        return breaks;
    }

    // #583, looksIn: the user opens the plan on each missed day but never learns
    [Theory]
    [MemberData(nameof(Breaks))]
    public async Task MissedDays_NeverPileUp(int missed, bool looksIn, int? exam, int goals)
    {
        List<Guid> topics = [];
        for (var goal = 0; goal < goals; goal++)
        {
            topics.AddRange(AddGoal(exam is { } days ? days + (goal * 4) : null).Topics);
        }

        // two days of learning before the break
        for (var day = 0; day < 2; day++)
        {
            foreach (var block in (await WeekAsync()).Today.Blocks)
            {
                world.Finish(block);
            }

            EndDay();
        }

        for (var day = 0; day < missed; day++)
        {
            // the day before the first one was learned, so its plan stays
            if (looksIn)
            {
                await (day == 0 ? WeekAsync() : AssertPlannedLikeTheFirstTimeAsync());
            }

            EndDay();
        }

        var back = await AssertPlannedLikeTheFirstTimeAsync();

        Assert.Equal(Minutes, back.Today.Blocks.Sum(block => block.Block.Minutes));
        Assert.All(back.Today.Blocks, block => Assert.False(block.Done));

        TurnMastery(topics);
        var after = await WeekAsync();
        Assert.Equal(back.Days.Take(2).SelectMany(day => day.Blocks), after.Days.Take(2).SelectMany(day => day.Blocks));
    }

    // looking at the plan is no learning
    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(7)]
    public async Task NeverLearnedTopic_StaysNew_AfterTheBreak(int missed)
    {
        var goal = world.AddGoal("Bio", Start.AddDays(30));
        for (var topic = 0; topic < 4; topic++)
        {
            world.AddTopic(goal, 50, TopicState.New);
        }

        var learned = (await WeekAsync()).Today.Blocks.First(block => block.Block.Kind == BlockKind.Learn);
        world.Finish(learned);
        world.Standings![learned.Block.TopicId] = new(60, TopicState.Building);
        for (var day = 0; day < missed; day++)
        {
            world.Now = world.Now.AddDays(1);
            await WeekAsync();
        }

        world.Now = world.Now.AddDays(1);
        var today = (await AssertPlannedLikeTheFirstTimeAsync()).Days[0];

        Assert.Equal(learned.Block.TopicId, Assert.Single(today.Blocks, block => block.Block.Kind == BlockKind.Review).Block.TopicId);
        var others = today.Blocks.Where(block => block.Block.TopicId != learned.Block.TopicId).ToList();
        Assert.NotEmpty(others);
        Assert.All(others, block => Assert.Equal(BlockReasonKind.New, today.Reasons[block.Id].Kind));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(7)]
    public async Task TooLittleTimeLeft_ShortensByTheRule_AndSaysSo(int missed)
    {
        var goal = world.AddGoal("Bio", Start.AddDays(missed + 5));
        for (var topic = 0; topic < 12; topic++)
        {
            world.AddTopic(goal, 10, TopicState.Weakness, size: 4);
        }

        foreach (var day in new[] { 0, 1 })
        {
            world.Now = Start.AddDays(day).ToDateTime(new TimeOnly(10, 0), DateTimeKind.Utc);
            world.Finish((await WeekAsync()).Today.Blocks[0]);
        }

        world.Now = world.Now.AddDays(1);
        await WeekAsync();
        world.Now = world.Now.AddDays(missed);

        var week = await AssertPlannedLikeTheFirstTimeAsync();

        Assert.Contains(goal, week.Today.Overbooked.Keys);
    }

    private async Task<WeekPlanResult> AssertPlannedLikeTheFirstTimeAsync()
    {
        var fresh = await FreshAsync();
        var week = await WeekAsync();

        AssertSame(fresh, week);
        Assert.All(week.Days, day => Assert.InRange(day.Blocks.Sum(block => block.Block.Minutes), 0, Minutes));
        AssertSame(week, await WeekAsync());
        return week;
    }

    private async Task AssertStaysAsShownAsync(List<Guid> topics)
    {
        var shown = world.Kept.Days[1].Blocks.Select(block => block.Id);
        TurnMastery(topics);
        Assert.NotEqual(shown, (await FreshAsync()).Today.Blocks.Select(block => block.Id));

        Assert.Equal(shown, (await WeekAsync()).Today.Blocks.Select(block => block.Id));
    }

    // what someone without a stored plan would get, nothing of it is kept
    private async Task<WeekPlanResult> FreshAsync()
    {
        var kept = world.Kept;
        world.Kept = KeptPlan.None;
        var week = await WeekAsync();
        world.Kept = kept;
        return week;
    }

    // the plan of the second day is stored, the clock shows the third
    private async Task<List<Guid>> LookedInYesterdayAsync()
    {
        var topics = AddGoal(exam: 14).Topics;
        world.Finish((await WeekAsync()).Today.Blocks[0]);
        world.Now = world.Now.AddDays(1);
        await WeekAsync();
        world.Now = world.Now.AddDays(1);
        return topics;
    }

    private (Guid Goal, List<Guid> Topics) AddGoal(int? exam)
    {
        var goal = world.AddGoal("Bio", exam is { } days ? Start.AddDays(days) : null);
        return (goal,
        [
            world.AddTopic(goal, 20, TopicState.Weakness),
            world.AddTopic(goal, 50, TopicState.Building),
            world.AddTopic(goal, 70, TopicState.Building),
            world.AddTopic(goal, 85, TopicState.Secure),
        ]);
    }

    private void TurnMastery(List<Guid> topics)
    {
        world.Standings![topics[0]] = new(92, TopicState.Secure);
        world.Standings![topics[3]] = new(10, TopicState.Weakness);
    }

    private void EndDay()
    {
        foreach (var (topic, standing) in world.Standings!.ToList())
        {
            var mastery = Math.Max(0, standing.Mastery - 2);
            world.Standings![topic] = new(mastery, mastery < 50 ? TopicState.Weakness : mastery < 80 ? TopicState.Building : TopicState.Secure);
        }

        world.Now = world.Now.AddDays(1);
    }

    private void KeepOfYesterday(Func<KeptBlock, bool> stays) =>
        world.Kept = world.Kept with { Days = [world.Kept.Days[0] with { Blocks = [.. world.Kept.Days[0].Blocks.Where(stays)] }, world.Kept.Days[1]] };

    private static void AssertSame(WeekPlanResult expected, WeekPlanResult actual) =>
        Assert.Equal(expected.Days.SelectMany(day => day.Blocks), actual.Days.SelectMany(day => day.Blocks));

    private Task<WeekPlanResult> WeekAsync() => world.Plans().WeekAsync(TestContext.Current.CancellationToken);
}