using Edvaniq.Services.Planning.Domain;

namespace Edvaniq.Services.Planning.UnitTests;

// #1188: one plan for all learning goals
public class GoalsPlannerTests
{
    private static readonly DateTime Now = new(2026, 11, 16, 10, 0, 0, DateTimeKind.Utc);
    private static readonly DateOnly Today = new(2026, 11, 16);

    private static readonly Guid First = new("00000000-0000-0000-0000-0000000000a1");
    private static readonly Guid Second = new("00000000-0000-0000-0000-0000000000a2");
    private static readonly Guid A = new("00000000-0000-0000-0000-00000000000a");
    private static readonly Guid B = new("00000000-0000-0000-0000-00000000000b");
    private static readonly Guid C = new("00000000-0000-0000-0000-00000000000c");
    private static readonly Guid D = new("00000000-0000-0000-0000-00000000000d");

    private static readonly DailyBudget Budget = DailyBudget.Uniform(30);

    [Fact]
    public void AllGoalsWithMaterial_GetBlocks_WithinTheirShare()
    {
        var week = Week([new(First, Today.AddDays(7), [A, B]), new(Second, null, [C, D])], Introduced(A, B, C, D));

        Assert.All(week.Days, day => Assert.Equal(30, day.Goals.Sum(MinutesOf)));
        Assert.All(week.Days.SelectMany(day => day.Goals), goal => Assert.True(goal.Minutes > 0 && MinutesOf(goal) == goal.Minutes));
        Assert.Equal([20, 10], week.Days[0].Goals.Select(goal => goal.Minutes));
        Assert.All(week.Days[0].Goals[0].Fresh, block => Assert.Contains(block.TopicId, new[] { A, B }));
        Assert.All(week.Days[0].Goals[1].Fresh, block => Assert.Contains(block.TopicId, new[] { C, D }));
    }

    [Theory]
    [InlineData("noTopics")]
    [InlineData("notReady")]
    [InlineData("mastered")]
    [InlineData("examToday")]
    [InlineData("examOver")]
    public void GoalWithNothingToLearn_TakesNoMinutes(string why)
    {
        var standings = Introduced(A, B, C);
        standings[C] = new(why == "mastered" ? 100 : 20, TopicState.Building);
        DateOnly? exam = why switch { "examToday" => Today, "examOver" => Today.AddDays(-1), _ => null };
        var idle = new GoalToPlan(Second, exam, why == "noTopics" ? [] : [C]);
        HashSet<Guid> ready = why == "notReady" ? [A, B] : [A, B, C];
        var busy = new GoalToPlan(First, Today.AddDays(20), [A, B]);

        var both = GoalsPlanner.Week([idle, busy], standings, Budget, Now, ready);
        var alone = GoalsPlanner.Week([busy], standings, Budget, Now, ready);

        Assert.Equal(Text(alone), Text(both));
        Assert.All(both.Plan.Days, day => Assert.Equal(30, day.Blocks.Sum(block => block.Minutes)));
        Assert.Null(both.Plan.Today.Empty);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(20)]
    public void SingleGoal_GetsTheWholeBudget(int? daysToExam)
    {
        var week = Week([new(First, daysToExam is { } days ? Today.AddDays(days) : null, [A, B])], Introduced(A, B));

        Assert.All(week.Days.Take(daysToExam ?? 7), day => Assert.Equal((30, 30), (MinutesOf(day.Goals[0]), day.Goals[0].Minutes)));
    }

    // from the exam day on its minutes go to the other goal
    [Fact]
    public void ExamDate_EndsTheDaysOfItsGoal()
    {
        var week = Week([new(First, Today.AddDays(3), [A, B]), new(Second, null, [C, D])], Introduced(A, B, C, D));

        Assert.All(week.Days.Take(3), day => Assert.All(day.Goals, goal => Assert.NotEmpty(goal.Fresh)));
        Assert.All(week.Days.Skip(3), day => Assert.Empty(day.Goals[0].Fresh));
        Assert.All(week.Days.Skip(3), day => Assert.Equal(30, MinutesOf(day.Goals[1])));
        Assert.Equal(7, week.Plan.DaysShown);
    }

    // the same topics are spread over the days that are left
    [Fact]
    public void ExamDate_DecidesHowTheMaterialIsSpread()
    {
        Guid[] topics = [.. Enumerable.Range(1, 12).Select(i => new Guid(i, 0, 0, new byte[8]))];

        var soon = Week([new(First, Today.AddDays(4), topics)], []);
        var late = Week([new(First, Today.AddDays(21), topics)], []);

        Assert.Equal(4, soon.Plan.DaysShown);
        Assert.NotEmpty(soon.Plan.Shortened);
        Assert.Equal(7, late.Plan.DaysShown);
        Assert.Empty(late.Plan.Shortened);
    }

    [Theory]
    [InlineData(0, TodayPlanEmpty.ExamToday)]
    [InlineData(-1, TodayPlanEmpty.ExamOver)]
    public void ExamDayAndAfter_HaveNoBlocks_AndSayWhy(int daysToExam, TodayPlanEmpty reason)
    {
        var week = Week([new(First, Today.AddDays(daysToExam), [A, B])], Introduced(A, B));

        Assert.All(week.Plan.Days, day => Assert.Empty(day.Blocks));
        Assert.Equal((reason, reason), (week.Plan.Empty, week.Plan.Today.Empty));
    }

    [Theory]
    [InlineData(true, true, true, true, TodayPlanEmpty.ExamToday)]
    [InlineData(false, true, true, true, TodayPlanEmpty.QuestionsPending)]
    [InlineData(false, false, true, true, TodayPlanEmpty.AllMastered)]
    [InlineData(false, false, false, true, TodayPlanEmpty.ExamOver)]
    [InlineData(false, false, false, false, TodayPlanEmpty.NoTopics)]
    public void EmptyPlan_NamesTheMostUsefulReason(bool today, bool pending, bool mastered, bool over, TodayPlanEmpty expected)
    {
        List<GoalToPlan> goals = [new(new Guid(1, 0, 0, new byte[8]), null, [])];
        var standings = new Dictionary<Guid, TopicStanding> { [C] = new(100, TopicState.Secure) };
        void Add(bool wanted, DateOnly? exam, Guid topic)
        {
            if (wanted)
            {
                goals.Add(new GoalToPlan(Guid.NewGuid(), exam, [topic]));
            }
        }

        Add(today, Today, A);
        Add(pending, null, B);
        Add(mastered, null, C);
        Add(over, Today.AddDays(-3), D);

        var week = GoalsPlanner.Week(goals, standings, Budget, Now, new HashSet<Guid> { A, C, D });

        Assert.Equal(expected, week.Plan.Today.Empty);
    }

    [Fact]
    public void WithoutAnyGoal_ThereAreNoTopics()
    {
        Assert.Equal(TodayPlanEmpty.NoTopics, Week([], []).Plan.Today.Empty);
    }

    [Fact]
    public void Day_StartsWithAllReviews_ThenTheNearestExam()
    {
        GoalToPlan[] goals = [new(First, null, [A, B]), new(Second, Today.AddDays(9), [C, D])];

        var blocks = Week(goals, Introduced(A, B, C, D), DailyBudget.Uniform(60)).Plan.Today.Blocks;

        Assert.Equal(blocks.OrderBy(block => block.Kind == BlockKind.Learn).Select(block => block.Kind), blocks.Select(block => block.Kind));
        Assert.Equal(2, blocks.Count(block => block.Kind == BlockKind.Review));
        foreach (var kind in Enum.GetValues<BlockKind>())
        {
            var ofSecond = blocks.Where(block => block.Kind == kind).Select(block => block.TopicId == C || block.TopicId == D).ToList();
            Assert.Equal(ofSecond.OrderDescending(), ofSecond);
        }
    }

    // more goals than five minute steps: the nearest exams go first
    [Fact]
    public void MoreGoalsThanTheBudgetHasSteps_StayWithinTheBudget()
    {
        var goals = Enumerable.Range(1, 5).Select(i => new GoalToPlan(new Guid(i, 0, 0, new byte[8]), Today.AddDays(10 - i), [new Guid(i, 1, 0, new byte[8])])).ToList();

        var week = Week(goals, Introduced([.. goals.SelectMany(goal => goal.TopicIds)]), DailyBudget.Uniform(12));

        Assert.Equal(12, week.Days[0].Goals.Sum(MinutesOf));
        Assert.Equal([7, 5, 0, 0, 0], week.Days[0].Goals.Select(MinutesOf));
    }

    // The planner fills a share completely or not at all. A failure names its run.
    [Fact]
    public void RandomGoals_FillEveryShareCompletely()
    {
        for (var run = 0; run < 2000; run++)
        {
            var random = new Random(1188 + run);
            var tight = random.Next(2) == 0;
            var budget = DailyBudget.Of(Enum.GetValues<DayOfWeek>().ToDictionary(day => day, _ => random.Next(1, tight ? 21 : 121)));
            var standings = new Dictionary<Guid, TopicStanding>();
            var ready = new HashSet<Guid>();
            var goals = Enumerable.Range(1, random.Next(1, 7)).Select(i =>
            {
                Guid[] topics = [.. Enumerable.Range(1, random.Next(6)).Select(n => new Guid(i, (short)n, 0, new byte[8]))];
                foreach (var topic in topics)
                {
                    if (random.Next(3) > 0)
                    {
                        standings[topic] = new(random.Next(4) == 0 ? 100 : random.Next(101), (TopicState)random.Next(4));
                    }

                    if (random.Next(5) > 0)
                    {
                        ready.Add(topic);
                    }
                }

                DateOnly? exam = random.Next(4) switch { 0 => null, 1 => Today.AddDays(random.Next(-2, 1)), 2 => Today.AddDays(random.Next(1, 4)), _ => Today.AddDays(random.Next(4, 40)) };
                return new GoalToPlan(new Guid(i, 0, 0, new byte[8]), exam, topics) { Sizes = topics.ToDictionary(topic => topic, _ => random.Next(1, 6)) };
            }).ToList();
            var working = goals.Where(goal => goal.TopicIds.Any(topic => ready.Contains(topic) && standings.GetValueOrDefault(topic)?.Mastery != 100)).ToList();

            var week = GoalsPlanner.Week(goals, standings, budget, Now, ready);

            foreach (var day in week.Days)
            {
                var active = working.Where(goal => goal.ExamDay is null || goal.ExamDay > day.StudyDay).Select(goal => goal.LearningGoalId).ToHashSet();
                Assert.True(day.Goals.All(goal => MinutesOf(goal) == goal.Minutes), $"run {run}: a share on {day.StudyDay} is not filled");
                Assert.True(day.Goals.Where(goal => goal.Minutes > 0).All(goal => active.Contains(goal.LearningGoalId)), $"run {run}: minutes for a goal with nothing to learn");
                Assert.True(
                    day.Goals.Sum(goal => goal.Minutes) == (active.Count > 0 ? budget.MinutesOn(day.StudyDay) : 0), $"run {run}: {day.StudyDay} is not the budget");
            }

            goals.Reverse();
            Assert.Equal(Text(week), Text(GoalsPlanner.Week(goals, standings, budget, Now, ready)));
        }
    }

    private static GoalsWeek Week(IReadOnlyCollection<GoalToPlan> goals, Dictionary<Guid, TopicStanding> standings, DailyBudget? budget = null) =>
        GoalsPlanner.Week(goals, standings, budget ?? Budget, Now);

    private static Dictionary<Guid, TopicStanding> Introduced(params Guid[] topics) =>
        topics.ToDictionary(topic => topic, _ => new TopicStanding(20, TopicState.Building));

    private static int MinutesOf(GoalDay goal) => goal.Fresh.Sum(block => block.Minutes);

    private static string Text(GoalsWeek week) =>
        string.Join("|", week.Plan.Days.Select(day => $"{day.StudyDay:O} {string.Join(" ", day.Blocks.Select(block => $"{block.Kind}{block.TopicId}:{block.Minutes}"))}"));
}