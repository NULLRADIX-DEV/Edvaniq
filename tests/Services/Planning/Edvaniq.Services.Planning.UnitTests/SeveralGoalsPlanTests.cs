using Edvaniq.Services.Planning.Domain;

namespace Edvaniq.Services.Planning.UnitTests;

// #1188: what a user with several learning goals sees and can start today
public class SeveralGoalsPlanTests
{
    private static readonly DateOnly Today = new(2026, 11, 16);

    private readonly PlanWorld world = new();

    [Fact]
    public async Task EveryBlock_NamesItsGoal_WithOneCallPerSource()
    {
        var (exam, free) = (world.AddGoal("Prüfung", Today.AddDays(7)), world.AddGoal("Frei"));
        var topics = new Dictionary<Guid, Guid>
        {
            [world.AddTopic(exam)] = exam,
            [world.AddTopic(free)] = free,
            [world.AddTopic(PlanWorld.DefaultGoal)] = PlanWorld.DefaultGoal,
        };

        var week = await world.Plans().WeekAsync(TestContext.Current.CancellationToken);

        Assert.Equal((1, 1), (world.MasteryCalls, world.PoolCalls));
        Assert.All(week.Days.SelectMany(day => day.Blocks), block => Assert.Equal(topics[block.Block.TopicId], block.LearningGoalId));
        Assert.Equal(topics.Values.Order(), week.Today.Blocks.Select(block => block.LearningGoalId).Distinct().Order());
        Assert.Equal(30, week.Today.Blocks.Sum(block => block.Block.Minutes));
        Assert.Equal(Today.AddDays(7), week.Today.NextExam);
        Assert.Equal([exam, free], week.Today.Goals.Select(goal => goal.Id));
    }

    [Fact]
    public async Task TopicsOfAnUnknownGoal_AreNotPlanned()
    {
        world.AddTopic(Guid.NewGuid());

        var today = await TodayAsync();

        Assert.Empty(today.Blocks);
        Assert.Equal((TodayPlanEmpty.NoTopics, 0), (today.Plan.Empty, world.MasteryCalls));
    }

    // #539: once the default goal is deleted, its id is as unknown as any other
    [Fact]
    public async Task DeletedDefaultGoal_IsNotPlanned_ItsSuccessorIs()
    {
        world.DefaultId = LearningGoal.DefaultIdFor(PlanWorld.Owner, 1);
        world.AddTopic(PlanWorld.DefaultGoal);
        var topic = world.AddTopic(world.DefaultId);

        var today = await TodayAsync();

        Assert.NotEmpty(today.Blocks);
        Assert.All(today.Blocks, block => Assert.Equal((topic, world.DefaultId), (block.Block.TopicId, block.LearningGoalId)));
    }

    // a new goal cuts the share of the first one, the block somebody works on stays as it is
    [Fact]
    public async Task StartedBlock_StaysAndComesNext_WhenItsGoalGetsLess()
    {
        var first = world.AddGoal("Erstes");
        world.AddTopic(first);
        var block = (await TodayAsync()).Blocks.First(entry => entry.Block.Minutes == 15);
        world.Started.Add(new StartedBlock(block.Id, first, block.Block));
        var second = world.AddGoal("Zweites", Today.AddDays(1));
        world.AddTopic(second);

        var today = await TodayAsync();

        Assert.Equal(block, Assert.Single(today.Blocks, entry => entry.Id == block.Id));
        Assert.Equal(block.Id, today.NextBlockId);
        Assert.True(today.Blocks.Sum(entry => entry.Block.Minutes) <= 30);
        Assert.Contains(today.Blocks, entry => entry.LearningGoalId == second);
    }

    [Theory]
    [InlineData("hidden")]
    [InlineData("notReady")]
    [InlineData("examToday")]
    public async Task StartedBlock_Goes_WhenItsTopicCannotBeLearnedToday(string why)
    {
        var goal = world.AddGoal("Ziel", why == "examToday" ? Today : null);
        var topic = world.AddTopic(goal, ready: why != "notReady");
        world.AddTopic(PlanWorld.DefaultGoal);
        if (why == "hidden")
        {
            world.Topics.RemoveAll(known => known.TopicId == topic);
        }

        var started = Guid.NewGuid();
        world.Started.Add(new StartedBlock(started, goal, new Block(topic, 15)));

        var today = await TodayAsync();

        Assert.DoesNotContain(today.Blocks, block => block.Id == started);
        Assert.NotEqual(started, today.NextBlockId);
        Assert.NotEmpty(today.Blocks);
    }

    [Fact]
    public async Task DoneBlock_CountsForItsOwnGoal()
    {
        var (first, second) = (world.AddGoal("Erstes"), world.AddGoal("Zweites"));
        world.AddTopic(first);
        world.AddTopic(second);
        foreach (var block in (await TodayAsync()).Blocks.Where(block => block.LearningGoalId == first))
        {
            world.Done.Add(DoneBlock.Create(block.Id, PlanWorld.Owner, first, Today, block.Block, world.Now));
        }

        var today = await TodayAsync();

        Assert.All(today.Blocks, block => Assert.Equal(block.LearningGoalId == first, block.Done));
        Assert.Equal(15, today.Blocks.Where(block => block.LearningGoalId == second).Sum(block => block.Block.Minutes));
        Assert.Equal(DailyGoalState.Open, today.DailyGoal);
    }

    // what was done on the morning of a changed exam date still counts
    [Fact]
    public async Task DoneBlock_Stays_WhenTheExamMovesToToday()
    {
        var goal = world.AddGoal("Ziel", Today);
        var topic = world.AddTopic(goal);
        world.Done.Add(DoneBlock.Create(Guid.NewGuid(), PlanWorld.Owner, goal, Today, new Block(topic, 15), world.Now));

        var today = await TodayAsync();

        Assert.True(Assert.Single(today.Blocks).Done);
        Assert.Equal((DailyGoalState.Reached, (Guid?)null), (today.DailyGoal, today.NextBlockId));
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(-1, false)]
    public async Task Bonus_TakesTheWeakestTopicOfAllGoals_ButNoneAfterItsExam(int daysToExam, bool possible)
    {
        var exam = world.AddGoal("Prüfung", Today.AddDays(daysToExam));
        var weakest = world.AddTopic(exam, 10, TopicState.Weakness);
        var free = world.AddGoal("Frei");
        var other = world.AddTopic(free, 40, TopicState.Weakness);

        var today = await TodayAsync();

        Assert.Equal(possible ? new(weakest, exam) : new(other, free), today.Bonus);
    }

    // the day of the exam ends at four in the morning like any study day
    [Theory]
    [InlineData("2026-11-17T02:59:00Z", TodayPlanEmpty.ExamToday, 0)]
    [InlineData("2026-11-17T03:01:00Z", TodayPlanEmpty.ExamOver, null)]
    public async Task ExamDay_TurnsWithTheStudyDay(string now, TodayPlanEmpty reason, int? daysToExam)
    {
        world.Now = DateTime.Parse(now, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AdjustToUniversal);
        world.AddTopic(world.AddGoal("Prüfung", Today));

        var today = await TodayAsync();

        Assert.Equal(reason, today.Plan.Empty);
        Assert.Equal(daysToExam, TodayPlanner.DaysToExam(today.Plan.StudyDay, today.NextExam));
    }

    // #520
    [Fact]
    public async Task ACompletedGoal_IsGone_AndTheOtherOneKeepsTheWholeBudget()
    {
        var (over, open) = (world.AddGoal("Vorbei", Today.AddDays(-1)), world.AddGoal("Offen"));
        world.AddTopic(over, 10, TopicState.Weakness);
        world.AddTopic(open);
        world.Complete(over);

        var week = await world.Plans().WeekAsync(TestContext.Current.CancellationToken);

        Assert.Equal([open], week.Today.Goals.Select(goal => goal.Id));
        Assert.All(week.Days, day => Assert.Equal((open, 30), (day.Blocks.Select(block => block.LearningGoalId).Distinct().Single(), day.Blocks.Sum(block => block.Block.Minutes))));
        Assert.Equal(open, week.Today.Bonus?.LearningGoalId);
    }

    // The first goal of a user has the default id, left out it would come back without its date
    [Fact]
    public async Task TheCompletedDefaultGoal_IsNotPlannedAgain()
    {
        world.AddTopic(world.AddGoal("Vorbei", Today.AddDays(-1), PlanWorld.DefaultGoal));
        world.Complete(PlanWorld.DefaultGoal);
        var open = world.AddGoal("Offen");
        world.AddTopic(open);

        var today = await TodayAsync();

        Assert.Equal([open], today.Blocks.Select(block => block.LearningGoalId).Distinct());
        Assert.Equal(open, today.Bonus?.LearningGoalId);
    }

    [Theory]
    [InlineData(false, TodayPlanEmpty.ExamOver)]
    [InlineData(true, TodayPlanEmpty.NoTopics)]
    public async Task WithACompletedGoal_AnEmptyPlanNamesTheRightReason(bool newGoalWithoutTopics, TodayPlanEmpty reason)
    {
        world.AddTopic(world.AddGoal("Vorbei", Today.AddDays(-1), PlanWorld.DefaultGoal));
        world.Complete(PlanWorld.DefaultGoal);
        if (newGoalWithoutTopics)
        {
            world.AddGoal("Neu");
        }

        var today = await TodayAsync();

        Assert.Empty(today.Blocks);
        Assert.Equal((reason, newGoalWithoutTopics ? 1 : 0), (today.Plan.Empty, today.Goals.Count));
    }

    private Task<Application.TodayPlanResult> TodayAsync() => world.Plans().TodayAsync(TestContext.Current.CancellationToken);
}