using Edvaniq.Services.Planning.Domain;

namespace Edvaniq.Services.Planning.UnitTests;

// #514: the hint that the time until the exam is not enough
public class OverbookedTests
{
    private static readonly DateTime Start = new(2026, 11, 16, 10, 0, 0, DateTimeKind.Utc);
    private static readonly DateOnly Today = DateOnly.FromDateTime(Start);

    // 15 learn minutes today and nine times 10, room for seven topics
    [Theory]
    [InlineData(6, 0)]
    [InlineData(7, 0)]
    [InlineData(8, 1)]
    [InlineData(14, 7)]
    [InlineData(100, 93)]
    public void NewTopics_TenDaysAhead(int topics, int without)
    {
        var plan = Plan(Topics(topics, New), 15, 10);

        AssertHint(plan, without == 0 ? null : OverbookedCause.Budget, [.. Enumerable.Range(topics - without + 1, without)]);
    }

    [Fact]
    public void WeaknessesOnly_WithTooFewMinutesEach_NamesNone()
    {
        var plan = Plan(Topics(3, Weak), 10, 5);

        AssertHint(plan, OverbookedCause.Budget, []);
        Assert.Empty(plan.Shortened);
        AssertHint(Plan(Topics(3, Weak), 20, 5), null, []);
    }

    [Fact]
    public void WeaknessesOnly_WithoutLearnTime_AreNamed() =>
        AssertHint(Plan(Topics(4, Weak), 10, 2), OverbookedCause.Budget, [3, 4]);

    // two days ahead is all final phase, no budget brings a new topic in
    [Theory]
    [InlineData(1, OverbookedCause.ExamTooClose)]
    [InlineData(2, OverbookedCause.ExamTooClose)]
    [InlineData(3, null)]
    public void NewTopicBesideAnIntroducedOne_NeedsADayBeforeTheFinalPhase(int daysToExam, OverbookedCause? cause)
    {
        List<TopicToPlan> topics = [new(Id(1), 1, 60), New(2)];

        AssertHint(Plan(topics, DailyBudget.MaxMinutes, daysToExam), cause, cause is null ? [] : [2]);
    }

    // too few minutes for a learn block, but the exam is far enough away
    [Fact]
    public void NoLearnTimeAtAll_FarFromTheExam_IsTheBudget() =>
        AssertHint(Plan([new(Id(1), 1, 60), New(2)], StudyPlanner.Step, 10), OverbookedCause.Budget, [2]);

    // only the first and the last two of seven days have time
    [Theory]
    [InlineData(0)]
    [InlineData(DailyBudget.MinMinutes)]
    public void FreeDaysBeforeTheExam_AloneAreNoHint(int freeMinutes)
    {
        List<TopicToPlan> topics = [new(Id(1), 1, 60), New(2)];

        AssertHint(PlanWithFreeDays(topics, [0, 5, 6], freeMinutes, 7), null, []);
    }

    // the only two days left are the final phase, but five free ones could take the new topic
    [Fact]
    public void OnlyFreeDaysBeforeTheFinalPhase_IsTheBudget() =>
        AssertHint(PlanWithFreeDays([new(Id(1), 1, 60), New(2)], [5, 6], 0, 7), OverbookedCause.Budget, [2]);

    // free days don't make the exam look further away either
    [Fact]
    public void FreeDayRightBeforeTheExam_StaysTooClose() =>
        AssertHint(PlanWithFreeDays([new(Id(1), 1, 60), New(2)], [0], 0, 2), OverbookedCause.ExamTooClose, [2]);

    [Fact]
    public void EverythingNew_WithTodayFree_CountsTheFirstDayWithTime()
    {
        AssertHint(PlanWithFreeDays(Topics(2, New), [3, 4], 0, 5), null, []);
        AssertHint(PlanWithFreeDays(Topics(8, New), [3, 4], 0, 5), OverbookedCause.Budget, [5, 6, 7, 8]);
    }

    // tomorrow is final phase as soon as today's topics are introduced
    [Theory]
    [InlineData(25, false)]
    [InlineData(45, true)]
    public void EverythingNew_TwoDaysAhead_HasToFitToday(int minutes, bool enough) =>
        AssertHint(Plan(Topics(3, New), minutes, 2), enough ? null : OverbookedCause.Budget, enough ? [] : [3]);

    [Theory]
    [InlineData(null)]
    [InlineData(StudyPlanner.MaxPlannedDays + 1)]
    public void WithoutAnExamInReach_NoHint(int? daysToExam) =>
        AssertHint(Plan(Topics(200, New), 15, daysToExam), null, []);

    [Theory]
    [InlineData(60, false)]
    [InlineData(90, true)]
    [InlineData(100, true)]
    public void IntroducedWithoutAWeakness_NoHint(int mastery, bool secure) =>
        AssertHint(Plan(Topics(50, number => new(Id(number), 1, mastery) { IsSecure = secure }), 10, 2), null, []);

    [Fact]
    public void TwoGoals_OnlyTheShortOneIsNamed()
    {
        var (full, light) = (Goal(1, 5, Enumerable.Range(1, 20)), Goal(2, 20, [21]));

        var week = Week([full, light], 30);

        Assert.Equal([full.LearningGoalId], week.Overbooked.Keys);
    }

    // one step a day, the first goal takes it until the exam of both
    [Fact]
    public void GoalWithoutAnyMinutes_IsNamed()
    {
        var (first, second) = (Goal(1, 3, [1]), Goal(2, 3, [2, 3]));

        var week = Week([first, second], StudyPlanner.Step);

        Assert.Equal(0, week.Candidates.Single(goal => goal.Day.LearningGoalId == second.LearningGoalId).Day.Minutes);
        var hint = week.Overbooked[second.LearningGoalId];
        Assert.Equal(OverbookedCause.Budget, hint.Cause);
        Assert.Equal([Id(2), Id(3)], hint.TopicIds);
    }

    [Fact]
    public void TopicWithoutReadyQuestions_DoesNotCount()
    {
        var goal = Goal(1, 3, Enumerable.Range(1, 20));

        Assert.Empty(Week([goal], 30, new HashSet<Guid> { Id(1) }).Overbooked);
        Assert.NotEmpty(Week([goal], 30).Overbooked);
    }

    [Fact]
    public async Task WithoutLearningEngine_NoHint_ButTheShareOfToday()
    {
        var world = new PlanWorld();
        var goal = world.AddGoal("Bio", Today.AddDays(3));
        for (var topic = 0; topic < 20; topic++)
        {
            world.AddTopic(goal, 50, TopicState.New);
        }

        var before = await world.Plans().TodayAsync(TestContext.Current.CancellationToken);
        world.Standings = null;
        var during = await world.Plans().TodayAsync(TestContext.Current.CancellationToken);

        Assert.Equal([goal], before.Overbooked.Keys);
        Assert.Empty(during.Overbooked);
        Assert.Equal((30, 30), (before.Minutes[goal], during.Minutes[goal]));
    }

    // the smallest budget without a hint on the first day has to last until the exam
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void WhoFollowsThePlan_NeverGetsAHintLater(bool sameSize, bool allNew)
    {
        var followed = 0;
        for (var seed = 0; seed < 300; seed++)
        {
            var random = new Random(seed);
            var learner = Enumerable.Range(1, random.Next(1, 13)).Select(number => Learned.Random(random, number, sameSize, allNew)).ToList();
            var daysToExam = random.Next(1, 15);
            var exam = Today.AddDays(daysToExam);
            var minutes = Enumerable.Range(1, DailyBudget.MaxMinutes / StudyPlanner.Step)
                .Select(step => step * StudyPlanner.Step)
                .FirstOrDefault(minutes => PlanOf(learner, minutes, Today, exam).Overbooked is null);
            if (minutes == 0)
            {
                Assert.Equal(OverbookedCause.ExamTooClose, PlanOf(learner, DailyBudget.MaxMinutes, Today, exam).Overbooked!.Cause);
                continue;
            }

            followed++;
            for (var day = Today; day < exam; day = day.AddDays(1))
            {
                var plan = PlanOf(learner, minutes, day, exam);
                Assert.True(plan.Overbooked is null, $"seed {seed}: a hint {exam.DayNumber - day.DayNumber} days before the exam with {minutes} minutes.");
                foreach (var block in plan.Days.Where(planned => planned.StudyDay == day).SelectMany(planned => planned.Blocks))
                {
                    learner.Single(topic => topic.Id == block.TopicId).Learn(block.Kind, day);
                }

                learner.ForEach(topic => topic.Fade());
            }
        }

        Assert.True(followed > 200, $"Only {followed} goals had enough time.");
    }

    private static void AssertHint(StudyPlan plan, OverbookedCause? cause, int[] topics)
    {
        Assert.Equal(cause, plan.Overbooked?.Cause);
        Assert.Equal(topics.Select(Id), plan.Overbooked?.TopicIds ?? []);
    }

    private static StudyPlan Plan(IReadOnlyCollection<TopicToPlan> topics, int minutes, int? daysToExam) =>
        StudyPlanner.Plan(topics, DailyBudget.Uniform(minutes), Today, daysToExam is { } days ? Today.AddDays(days) : null);

    // 60 minutes on the named days, counted from today
    private static StudyPlan PlanWithFreeDays(IReadOnlyCollection<TopicToPlan> topics, int[] daysWithTime, int freeMinutes, int daysToExam) =>
        StudyPlanner.Plan(
            topics, day => daysWithTime.Contains(day.DayNumber - Today.DayNumber) ? 60 : freeMinutes, Today, Today.AddDays(daysToExam));

    private static StudyPlan PlanOf(IEnumerable<Learned> learner, int minutes, DateOnly day, DateOnly exam) =>
        StudyPlanner.Plan([.. learner.Select(topic => topic.ToPlan())], DailyBudget.Uniform(minutes), day, exam);

    private static GoalToPlan Goal(int number, int daysToExam, IEnumerable<int> topics) =>
        new(Id(1000 + number), Today.AddDays(daysToExam), [.. topics.Select(Id)]);

    private static GoalsWeek Week(IReadOnlyCollection<GoalToPlan> goals, int minutes, IReadOnlySet<Guid>? ready = null) =>
        GoalsPlanner.Week(
            goals,
            goals.SelectMany(goal => goal.TopicIds).ToDictionary(topic => topic, _ => new TopicStanding(50, TopicState.New)),
            DailyBudget.Uniform(minutes),
            Start,
            ready);

    private static List<TopicToPlan> Topics(int count, Func<int, TopicToPlan> create) => [.. Enumerable.Range(1, count).Select(create)];

    private static TopicToPlan New(int number) => new(Id(number), 1, 50, IsNew: true, Rank: number);

    private static TopicToPlan Weak(int number) => new(Id(number), 1, 30, IsWeakness: true, Rank: number);

    private static Guid Id(int number) => new($"00000000-0000-0000-0000-{number:x12}");

    // answers everything right
    private sealed class Learned(int number, int size, double mastery, bool isNew)
    {
        private double mastery = mastery;
        private bool isNew = isNew;
        private TopicPast past = TopicPast.None;

        public Guid Id { get; } = OverbookedTests.Id(number);

        private int Percent => (int)Math.Round(mastery, MidpointRounding.AwayFromZero);

        public static Learned Random(Random random, int number, bool sameSize, bool allNew)
        {
            var isNew = random.Next(4) == 0 || allNew;
            double[] starts = [30, 65, 90];
            return new(number, sameSize ? 1 : random.Next(1, 7), isNew ? 50 : starts[random.Next(3)], isNew);
        }

        public TopicToPlan ToPlan() => new(Id, size, Percent, isNew, !isNew && Percent < 50, Rank: number) { IsSecure = !isNew && Percent >= 80, Past = past };

        public void Learn(BlockKind kind, DateOnly day)
        {
            var answers = kind == BlockKind.Review ? 2 : 5;
            mastery = 100 - ((100 - mastery) * Math.Pow(0.75, answers));
            past = kind == BlockKind.Review ? past with { LastReview = day } : past with { FirstLearned = past.FirstLearned ?? day };
            isNew &= kind == BlockKind.Review;
        }

        // halves every 90 days like in LearningEngine
        public void Fade() => mastery *= isNew ? 1 : Math.Pow(0.5, 1 / 90.0);
    }
}