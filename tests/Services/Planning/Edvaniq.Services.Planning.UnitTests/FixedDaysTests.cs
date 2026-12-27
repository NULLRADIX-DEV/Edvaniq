using Edvaniq.Services.Planning.Application;
using Edvaniq.Services.Planning.Domain;

namespace Edvaniq.Services.Planning.UnitTests;

// #524: today and tomorrow stay as shown, only the days after follow a change
public class FixedDaysTests
{
    private static readonly DateOnly Start = new(2026, 11, 16);

    private readonly PlanWorld world = new() { Default = DailyBudget.Uniform(45) };

    [Fact]
    public async Task FallenMastery_ChangesOnlyTheDaysAfterTomorrow()
    {
        var (goal, topics) = await SettledGoalAsync(exam: 14);
        var before = await WeekAsync();

        world.Standings![topics[2]] = new(15, TopicState.Weakness);
        var after = await WeekAsync();

        AssertFixed(before, after);
        Assert.True(LearnMinutes(after, topics[2], from: 2) > LearnMinutes(before, topics[2], from: 2));
        Assert.Contains(world.Topics, topic => topic.LearningGoalId == goal);
    }

    // A46: every topic new, a session on the first one, its answers in
    [Theory]
    [InlineData(3, 60)]
    [InlineData(3, 75)]
    [InlineData(4, 65)]
    [InlineData(5, 65)]
    public async Task FirstSession_KeepsTheOpenBlocks_AndTheTopicGetsNoMoreTimeLater(int topics, int mastery)
    {
        world.Default = DailyBudget.Uniform(30);
        var goal = world.AddGoal("Bio");
        for (var i = 0; i < topics; i++)
        {
            world.AddTopic(goal, 50, TopicState.New);
        }

        var before = await WeekAsync();
        var block = before.Today.Blocks.First(entry => entry.Block.Kind == BlockKind.Learn);
        world.Finish(block);
        var waiting = await WeekAsync();
        world.Standings![block.Block.TopicId] = new(mastery, TopicState.Building);
        var after = await WeekAsync();

        Assert.Equal(before.Today.Blocks.Where(entry => entry.Id != block.Id), after.Today.Blocks.Where(entry => !entry.Done));
        Assert.Equal(before.Days[1].Blocks, after.Days[1].Blocks);
        Assert.True(
            LearnMinutes(after, block.Block.TopicId, from: 2) <= LearnMinutes(waiting, block.Block.TopicId, from: 2),
            $"{LearnMinutes(waiting, block.Block.TopicId, from: 2)} to {LearnMinutes(after, block.Block.TopicId, from: 2)} minutes");
    }

    [Fact]
    public async Task RisenMastery_TakesTimeFromTheDaysAfterTomorrow()
    {
        var (_, topics) = await SettledGoalAsync(exam: 14);
        var before = await WeekAsync();

        world.Standings![topics[0]] = new(90, TopicState.Secure);
        var after = await WeekAsync();

        AssertFixed(before, after);
        Assert.True(LearnMinutes(after, topics[0], from: 2) < LearnMinutes(before, topics[0], from: 2));
    }

    [Fact]
    public async Task EarlierExam_ChangesOnlyTheDaysAfterTomorrow()
    {
        var (goal, _) = await SettledGoalAsync(exam: 14);
        var before = await WeekAsync();

        MoveExam(goal, 5);
        var after = await WeekAsync();

        AssertFixed(before, after);
        Assert.All(after.Days.Take(4), day => Assert.NotEmpty(day.Blocks));
        Assert.All(after.Days.Skip(4), day => Assert.Empty(day.Blocks));
    }

    [Fact]
    public async Task NewTopicInAKnownGoal_ComesAfterTomorrow()
    {
        var (goal, _) = await SettledGoalAsync(exam: 14);
        var before = await WeekAsync();

        var added = world.AddTopic(goal, 50, TopicState.New);
        var after = await WeekAsync();

        AssertFixed(before, after);
        Assert.True(LearnMinutes(after, added, from: 2) > 0);
    }

    [Fact]
    public async Task DoneBlocks_StayInTheirPlace_WhateverChanges()
    {
        var (goal, topics) = await SettledGoalAsync(exam: 14);
        var before = await WeekAsync();
        var done = before.Today.Blocks[1];
        world.Finish(done);

        world.Standings![topics[0]] = new(95, TopicState.Secure);
        world.Standings![topics[1]] = new(10, TopicState.Weakness);
        MoveExam(goal, 6);
        world.AddTopic(goal, 50, TopicState.New);
        var after = await WeekAsync();

        Assert.True(after.Today.Blocks.Single(block => block.Id == done.Id).Done);
        Assert.Equal(before.Today.Blocks.Select(block => block.Id).Order(), after.Today.Blocks.Select(block => block.Id).Order());
        Assert.Equal(before.Days[1].Blocks, after.Days[1].Blocks);
    }

    [Fact]
    public async Task Tomorrow_ComesAsItWasShown()
    {
        await SettledGoalAsync(exam: 14);
        var shown = (await WeekAsync()).Days[1];

        world.Now = world.Now.AddDays(1);
        foreach (var topic in world.Standings!.Keys.ToList())
        {
            world.Standings[topic] = new(50, TopicState.Weakness);
        }

        Assert.Equal(shown.Blocks, (await WeekAsync()).Today.Blocks);
    }

    // until #526 a missed day changes nothing by itself
    [Fact]
    public async Task MissedDays_LeaveNothingBehind()
    {
        var (_, topics) = await SettledGoalAsync(exam: 14);
        await WeekAsync();

        world.Now = world.Now.AddDays(4);
        var after = await WeekAsync();

        Assert.Equal(45, after.Today.Blocks.Sum(block => block.Block.Minutes));
        Assert.Equal([Start.AddDays(5), Start.AddDays(6)], world.Kept.Days.Select(day => day.StudyDay));
        Assert.All(after.Today.Blocks, block => Assert.Contains(block.Block.TopicId, topics));
    }

    [Fact]
    public async Task SmallerBudget_KeepsBothDays_ALargerOneFillsThem()
    {
        await SettledGoalAsync(exam: 14);
        var before = await WeekAsync();

        world.Default = DailyBudget.Uniform(20);
        var smaller = await WeekAsync();
        world.Default = DailyBudget.Uniform(90);
        var larger = await WeekAsync();

        AssertFixed(before, smaller);
        Assert.All(smaller.Days.Skip(2), day => Assert.Equal(20, day.Blocks.Sum(block => block.Block.Minutes)));
        foreach (var day in new[] { 0, 1 })
        {
            Assert.Subset(larger.Days[day].Blocks.ToHashSet(), before.Days[day].Blocks.ToHashSet());
            Assert.InRange(larger.Days[day].Blocks.Sum(block => block.Block.Minutes), 85, 90);
        }
    }

    // gap 1: until the first session the plan follows the topics as they come in
    [Fact]
    public async Task TopicsOfANewGoal_ComeInOneByOne_UntilTheFirstSession()
    {
        var goal = world.AddGoal("Bio", Start.AddDays(14));
        var first = world.AddTopic(goal, 50, TopicState.New);
        Assert.Equal([first], LearnedOn(await WeekAsync(), 0));

        var second = world.AddTopic(goal, 50, TopicState.New);
        var both = await WeekAsync();
        Assert.Equal(new[] { first, second }.Order(), LearnedOn(both, 0).Order());

        world.Finish(both.Today.Blocks[0]);
        var third = world.AddTopic(goal, 50, TopicState.New);
        var after = await WeekAsync();

        Assert.DoesNotContain(third, LearnedOn(after, 0).Concat(LearnedOn(after, 1)));
        Assert.Contains(after.Days.Skip(2), day => day.Blocks.Any(block => block.Block.TopicId == third));
    }

    // gap 2: once, then the new goal is one like the others
    [Fact]
    public async Task ANewGoalWithTopics_SharesTheOpenBlocksOnce()
    {
        var (_, _) = await SettledGoalAsync(exam: 14);
        var before = await WeekAsync();
        world.Finish(before.Today.Blocks[0]);

        var added = world.AddGoal("Mathe", Start.AddDays(6));
        Assert.Equal(before.Days[1].Blocks, (await WeekAsync()).Days[1].Blocks);
        world.AddTopic(added, 20, TopicState.Weakness);
        var shared = await WeekAsync();

        Assert.True(shared.Today.Blocks.Single(block => block.Id == before.Today.Blocks[0].Id).Done);
        Assert.All(shared.Days.Take(2), day => Assert.Contains(day.Blocks, block => block.LearningGoalId == added));
        Assert.All(shared.Days.Take(2), day => Assert.Equal(45, day.Blocks.Sum(block => block.Block.Minutes)));

        world.Now = world.Now.AddDays(1);
        world.Standings![world.Topics[0].TopicId] = new(5, TopicState.Weakness);
        Assert.Equal(shared.Days[1].Blocks, (await WeekAsync()).Today.Blocks);
    }

    // it would never get a block after the fixed days
    [Fact]
    public async Task ExamMovedToTheDayAfterTomorrow_SharesTheOpenBlocksOnce_WhenTheGoalHasNone()
    {
        world.Default = DailyBudget.Uniform(5);
        var (big, _) = await SettledGoalAsync(exam: 4);
        var small = world.AddGoal("Mathe");
        world.AddTopic(small, 95, TopicState.Secure);
        await WeekAsync();
        world.Now = world.Now.AddDays(1);
        var before = await WeekAsync();
        Assert.All(before.Days.Take(2), day => Assert.All(day.Blocks, block => Assert.Equal(big, block.LearningGoalId)));

        MoveExam(small, 3);
        var after = await WeekAsync();

        Assert.Contains(after.Days.Take(2), day => day.Blocks.Any(block => block.LearningGoalId == small));
        var stores = world.Stores;
        AssertFixed(after, await WeekAsync());
        Assert.Equal(stores, world.Stores);
    }

    [Fact]
    public async Task ExamMovedToTomorrow_TakesTheGoalsBlocksOfTomorrow()
    {
        var (goal, _) = await SettledGoalAsync(exam: 14);
        var before = await WeekAsync();

        MoveExam(goal, 2);
        var after = await WeekAsync();

        Assert.Equal(before.Today.Blocks, after.Today.Blocks);
        Assert.Empty(after.Days[1].Blocks);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task ExamDayAndAfter_ShowOneEmptyDay(int exam)
    {
        var goal = world.AddGoal("Bio", Start.AddDays(exam));
        world.AddTopic(goal, 50);

        var week = await new WeekPlans(world.Plans()).ShownAsync(TestContext.Current.CancellationToken);

        Assert.Empty(Assert.Single(week.Days).Blocks);
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(3, false)]
    [InlineData(1, true)]
    [InlineData(2, true)]
    [InlineData(3, true)]
    public async Task ExamMovedClose_ShowsTheDaysBeforeIt(int days, bool learned)
    {
        var goal = world.AddGoal("Bio", Start.AddDays(30));
        world.AddTopic(goal, 50, TopicState.New);
        world.AddTopic(goal, 50, TopicState.New);
        var weeks = new WeekPlans(world.Plans());
        var before = await weeks.ShownAsync(TestContext.Current.CancellationToken);
        Assert.Equal(7, before.Days.Count);
        if (learned)
        {
            world.Finish(before.Today.Blocks[0]);
        }

        MoveExam(goal, days);
        var after = await new WeekPlans(world.Plans()).ShownAsync(TestContext.Current.CancellationToken);

        Assert.Equal(days, after.Days.Count);
        Assert.All(after.Days, day => Assert.NotEmpty(day.Blocks));
    }

    [Fact]
    public async Task TheSamePlanAgain_StoresNothing()
    {
        await SettledGoalAsync(exam: 14);
        var before = await WeekAsync();
        var stores = world.Stores;

        var again = await WeekAsync();

        Assert.Equal(before.Days.SelectMany(day => day.Blocks), again.Days.SelectMany(day => day.Blocks));
        Assert.Equal(stores, world.Stores);
    }

    // tomorrow was planned as if every open block of today got done
    [Theory]
    [InlineData(2, 30)]
    [InlineData(3, 45)]
    [InlineData(4, 45)]
    [InlineData(6, 60)]
    public async Task OnlyTheFirstBlockDone_TheNextDayStartsWithItsReview(int topics, int budget)
    {
        world.Default = DailyBudget.Uniform(budget);
        var goal = world.AddGoal("Bio");
        for (var i = 0; i < topics; i++)
        {
            world.AddTopic(goal, 50, TopicState.New);
        }

        var block = (await WeekAsync()).Today.Blocks[0];
        world.Finish(block);
        world.Standings![block.Block.TopicId] = new(70, TopicState.Building);
        await WeekAsync();
        world.Now = world.Now.AddDays(1);
        var next = (await WeekAsync()).Today;

        var review = Assert.Single(next.Blocks, entry => entry.Block.Kind == BlockKind.Review);
        Assert.Equal((block.Block.TopicId, review.Id), (review.Block.TopicId, next.NextBlockId));
        Assert.Equal(budget, next.Blocks.Sum(entry => entry.Block.Minutes));
    }

    // the example in docs/architecture.md#lernplan-eines-lernziels
    // a close exam would give the reason exam instead of continue
    [Theory]
    [InlineData(1, 30, null)]
    [InlineData(2, 30, null)]
    [InlineData(3, 45, null)]
    [InlineData(5, 60, null)]
    [InlineData(2, 30, 6)]
    [InlineData(3, 45, 6)]
    public async Task MissedNewTopic_IsStillNewTheNextDay(int topics, int budget, int? exam)
    {
        world.Default = DailyBudget.Uniform(budget);
        var goal = world.AddGoal("Bio", exam is { } days ? Start.AddDays(days) : null);
        for (var i = 0; i < topics; i++)
        {
            world.AddTopic(goal, 50, TopicState.New);
        }

        await WeekAsync();
        world.Now = world.Now.AddDays(1);
        var next = await WeekAsync();
        await WeekAsync();

        var learn = next.Today.Blocks.Where(block => block.Block.Kind == BlockKind.Learn).ToList();
        Assert.NotEmpty(learn);
        Assert.All(learn, block => Assert.Equal(BlockReasonKind.New, next.Days[0].Reasons[block.Id].Kind));
        Assert.All(
            world.Kept.Days[0].Blocks.Where(block => block.Block.Kind == BlockKind.Learn), block => Assert.Equal(BlockReasonKind.New, block.Reason));
    }

    [Fact]
    public async Task LearnedJustBeforeFour_KeepsTheNextDay_ThoughLearningEngineIsLate()
    {
        world.Default = DailyBudget.Uniform(30);
        world.Now = new DateTime(2026, 11, 17, 2, 50, 0, DateTimeKind.Utc);
        var goal = world.AddGoal("Bio");
        for (var i = 0; i < 3; i++)
        {
            world.AddTopic(goal, 50, TopicState.New);
        }

        world.Finish((await WeekAsync()).Today.Blocks[0]);
        var shown = await WeekAsync();
        Assert.Contains(shown.Days[1].Blocks, block => block.Block.Kind == BlockKind.Review);

        world.Now = world.Now.AddMinutes(15);
        world.Done.Clear();
        var next = await WeekAsync();

        Assert.Equal(shown.Days[1].Blocks, next.Days[0].Blocks);
        Assert.Equal(shown.Days[1].Reasons, next.Days[0].Reasons);
    }

    // the share of a goal moves with every change, its blocks of today don't
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MinutesOfAGoal_AreThoseOfItsBlocks(bool examMoves)
    {
        world.Default = DailyBudget.Uniform(60);
        var (goal, topics) = await SettledGoalAsync(exam: 14);
        var other = world.AddGoal("Mathe", Start.AddDays(14));
        world.AddTopic(other, 20, TopicState.Weakness);
        world.AddTopic(other, 50);
        await WeekAsync();
        world.Now = world.Now.AddDays(1);
        await WeekAsync();

        if (examMoves)
        {
            MoveExam(goal, 5);
        }
        else
        {
            foreach (var topic in topics)
            {
                world.Standings![topic] = new(100, TopicState.Secure);
            }
        }

        var today = (await WeekAsync()).Today;

        Assert.Contains(today.Blocks, block => block.LearningGoalId == goal && !block.Done);
        Assert.All(
            [goal, other],
            id => Assert.Equal(today.Blocks.Where(block => block.LearningGoalId == id).Sum(block => block.Block.Minutes), today.Minutes[id]));
    }

    [Fact]
    public async Task ThreeTopicsWithoutASession_TakeTurnsInTheReviews()
    {
        world.Default = DailyBudget.Uniform(30);
        var goal = world.AddGoal("Bio");
        var (a, b, c) = (world.AddTopic(goal, 30, TopicState.Weakness), world.AddTopic(goal, 60), world.AddTopic(goal, 90, TopicState.Secure));

        var reviews = (await WeekAsync()).Days.Select(day => day.Blocks.Single(block => block.Block.Kind == BlockKind.Review).Block).ToList();

        Assert.Equal([a, b, c, a, b, a, b], reviews.Select(block => block.TopicId));
        Assert.Equal((15, 15, 5), (MinutesOf(a), MinutesOf(b), MinutesOf(c)));

        int MinutesOf(Guid topic) => reviews.Where(block => block.TopicId == topic).Sum(block => block.Minutes);
    }

    [Fact]
    public async Task WithoutAnyTopic_NothingIsStored()
    {
        world.AddGoal("Bio");

        await WeekAsync();

        Assert.Equal((0, KeptPlan.None), (world.Stores, world.Kept));
    }

    // the first to store wins, the other one shows the same plan
    [Fact]
    public async Task TwoRequestsAtOnce_ShowTheSamePlan()
    {
        var goal = world.AddGoal("Bio", Start.AddDays(14));
        world.AddTopic(goal, 20, TopicState.Weakness);
        WeekPlanResult? other = null;
        world.BeforeStoring = () => other = WeekAsync().GetAwaiter().GetResult();

        var week = await WeekAsync();

        Assert.Equal(other!.Days.SelectMany(day => day.Blocks), week.Days.SelectMany(day => day.Blocks));
        Assert.Equal((1, 1), (world.Stores, world.Kept.Version));
        Assert.Equal(2, world.MasteryCalls);
    }

    [Fact]
    public async Task AGoalDeletedMeanwhile_IsNotStoredAgain()
    {
        var (goal, _) = await SettledGoalAsync(exam: 14);
        var other = world.AddGoal("Mathe");
        world.AddTopic(other, 40);
        world.BeforeStoring = () =>
        {
            world.Goals.RemoveAll(entry => entry.Id == goal);
            world.Topics.RemoveAll(topic => topic.LearningGoalId == goal);
            world.Kept = world.Kept with { Version = world.Kept.Version + 1 };
        };

        await WeekAsync();

        Assert.DoesNotContain(world.Kept.Goals, entry => entry.LearningGoalId == goal);
        Assert.DoesNotContain(world.Kept.Days.SelectMany(day => day.Blocks), block => block.LearningGoalId == goal);
    }

    [Fact]
    public async Task RemovedOrHiddenTopic_MakesRoomAtOnce()
    {
        var (_, topics) = await SettledGoalAsync(exam: 14);
        var before = await WeekAsync();
        var gone = LearnedOn(before, 0)[0];

        world.Topics.RemoveAll(topic => topic.TopicId == gone);
        var after = await WeekAsync();

        Assert.All(after.Days, day => Assert.DoesNotContain(day.Blocks, block => block.Block.TopicId == gone));
        Assert.All(after.Days.Take(2), day => Assert.InRange(day.Blocks.Sum(block => block.Block.Minutes), 41, 45));
        Assert.Subset(after.Today.Blocks.ToHashSet(), before.Today.Blocks.Where(block => block.Block.TopicId != gone).ToHashSet());
        Assert.NotEmpty(topics);
    }

    // new mastery and new topics every day, neither may touch today or tomorrow
    [Fact]
    public async Task RandomChanges_NeverMoveAShownBlock()
    {
        for (var seed = 0; seed < 150; seed++)
        {
            var random = new Random(seed);
            var changing = new PlanWorld { Default = DailyBudget.Uniform(random.Next(2, 13) * 5) };
            var goals = Enumerable.Range(0, random.Next(1, 4)).Select(i => changing.AddGoal($"Ziel {i}", random.Next(3) == 0 ? null : Start.AddDays(random.Next(9, 20)))).ToList();
            foreach (var goal in goals)
            {
                for (var topic = random.Next(1, 6); topic > 0; topic--)
                {
                    changing.AddTopic(goal, random.Next(100), (TopicState)random.Next(4), size: random.Next(1, 5));
                }
            }

            await changing.Plans().WeekAsync(TestContext.Current.CancellationToken);
            for (var day = 1; day < 7; day++)
            {
                changing.Now = changing.Now.AddDays(1);
                var before = await changing.Plans().WeekAsync(TestContext.Current.CancellationToken);
                foreach (var block in before.Today.Blocks.Where(_ => random.Next(2) == 0).ToList())
                {
                    changing.Finish(block);
                }

                foreach (var topic in changing.Standings!.Keys.ToList())
                {
                    var state = changing.Standings[topic].State;
                    var learned = changing.Pasts.GetValueOrDefault(topic)?.FirstLearned is not null;
                    changing.Standings[topic] = new(random.Next(100), state == TopicState.New && !learned ? state : (TopicState)random.Next(1, 4));
                }

                changing.AddTopic(goals[0], 50, TopicState.New);
                var after = await changing.Plans().WeekAsync(TestContext.Current.CancellationToken);

                foreach (var i in new[] { 0, 1 })
                {
                    var shown = before.Days[i].Blocks.Select(block => block.Id).ToHashSet();
                    Assert.True(shown.IsSubsetOf(after.Days[i].Blocks.Select(block => block.Id)), $"seed {seed}, day {day}: a shown block is gone.");
                    Assert.True(after.Days[i].Blocks.Sum(block => block.Block.Minutes) <= changing.Default.MinutesOn(after.Days[i].StudyDay), $"seed {seed}, day {day}: over budget.");
                }
            }
        }
    }

    // planned on an earlier day, so its blocks are fixed
    private async Task<(Guid Goal, List<Guid> Topics)> SettledGoalAsync(int exam)
    {
        var goal = world.AddGoal("Bio", Start.AddDays(exam));
        List<Guid> topics =
        [
            world.AddTopic(goal, 20, TopicState.Weakness),
            world.AddTopic(goal, 50, TopicState.Building),
            world.AddTopic(goal, 70, TopicState.Building),
            world.AddTopic(goal, 85, TopicState.Secure),
        ];
        await WeekAsync();
        world.Now = world.Now.AddDays(1);
        return (goal, topics);
    }

    private void MoveExam(Guid goal, int days)
    {
        var index = world.Goals.FindIndex(entry => entry.Id == goal);
        world.Goals.RemoveAt(index);
        world.AddGoal("Verschoben", Start.AddDays(days), goal);
    }

    private static void AssertFixed(WeekPlanResult before, WeekPlanResult after)
    {
        Assert.Equal(before.Days.Take(2).SelectMany(day => day.Blocks), after.Days.Take(2).SelectMany(day => day.Blocks));
        Assert.All(before.Days.Take(2), day => Assert.NotEmpty(day.Blocks));
    }

    private static int LearnMinutes(WeekPlanResult week, Guid topic, int from) =>
        week.Days.Skip(from).SelectMany(day => day.Blocks)
            .Where(block => block.Block.TopicId == topic && block.Block.Kind == BlockKind.Learn)
            .Sum(block => block.Block.Minutes);

    private static List<Guid> LearnedOn(WeekPlanResult week, int day) =>
        [.. week.Days[day].Blocks.Where(block => block.Block.Kind == BlockKind.Learn).Select(block => block.Block.TopicId).Distinct()];

    private Task<WeekPlanResult> WeekAsync() => world.Plans().WeekAsync(TestContext.Current.CancellationToken);
}