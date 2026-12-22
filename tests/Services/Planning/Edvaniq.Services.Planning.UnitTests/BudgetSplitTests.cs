using Edvaniq.Services.Planning.Domain;

namespace Edvaniq.Services.Planning.UnitTests;

public class BudgetSplitTests
{
    private const int Never = int.MaxValue;

    private static readonly DateOnly Today = new(2026, 11, 16);

    [Theory]
    [InlineData(10)]
    [InlineData(Never)]
    public void OneGoal_GetsTheWholeBudget(int days) =>
        Assert.Equal([60], Split(60, days));

    [Theory]
    [InlineData(60, 3, 21, 40, 20)]
    [InlineData(30, 3, 21, 20, 10)]
    [InlineData(60, 1, 21, 50, 10)]
    [InlineData(60, 7, Never, 40, 20)]
    public void TwoGoals_ShareByTheDaysToTheExam(int minutes, int first, int second, int firstShare, int secondShare) =>
        Assert.Equal([firstShare, secondShare], Split(minutes, first, second));

    [Fact]
    public void FourGoals_ShareByTheDaysToTheExam() =>
        Assert.Equal([30, 15, 10, 5], Split(60, 1, 3, 21, Never));

    [Theory]
    [InlineData(3, 21)]
    [InlineData(1, 7)]
    public void NearerExam_GetsMore(int nearer, int further)
    {
        var shares = Split(60, nearer, further);

        Assert.True(shares[0] > shares[1]);
    }

    [Fact]
    public void AlmostTheSameExamDay_CanGetTheSame() =>
        Assert.Equal([30, 30], Split(60, 20, 21));

    [Fact]
    public void SameExamDay_SharesEvenly_TheOddStepGoesToTheSmallerId()
    {
        Assert.Equal([30, 30], Split(60, 5, 5));
        Assert.Equal([20, 15], Split(35, 5, 5));
    }

    [Fact]
    public void GoalsWithoutExam_ShareEvenly() =>
        Assert.Equal([15, 15, 15, 15], Split(60, Never, Never, Never, Never));

    [Fact]
    public void GoalWithoutExam_KeepsItsBase_NextToUrgentExams() =>
        Assert.Equal(StudyPlanner.Step, Split(60, 1, 3, 21, Never)[3]);

    [Theory]
    [InlineData(20, 5, 5, 5, 5)]
    [InlineData(12, 7, 5, 0, 0)]
    [InlineData(3, 3, 0, 0, 0)]
    [InlineData(0, 0, 0, 0, 0)]
    public void SmallBudget_GoesToTheNearestExams_TheBaseOnlyWhenThereIsEnoughForAll(int minutes, params int[] expected) =>
        Assert.Equal(expected, Split(minutes, 1, 3, 21, Never));

    [Fact]
    public void CompletedGoal_GetsNothing_AndTheNearerExamMore()
    {
        GoalToShare[] goals = [Goal(1, 3), Goal(2, 21), Goal(3, 1) with { IsCompleted = true }];

        Assert.Equal([40, 20, 0], Shares(goals, 60));
    }

    [Fact]
    public void CompletedGoalWithoutExam_GetsNothing() =>
        Assert.Equal([0, 60], Shares([Goal(1, Never) with { IsCompleted = true }, Goal(2, Never)], 60));

    // the exception to nearer means more: no study day is left
    [Fact]
    public void ExamToday_GetsNothing() =>
        Assert.Equal([0, 60], Split(60, 0, 3));

    [Fact]
    public void ExamOver_NotCompleted_GetsNothing() =>
        Assert.Equal([0, 60], Split(60, -2, 3));

    [Fact]
    public void NoGoalWithAStudyDayLeft_LeavesTheBudgetUnused() =>
        Assert.Equal([0, 0], Split(60, 0, -2));

    [Fact]
    public void NoGoals_GiveAnEmptySplit() =>
        Assert.Empty(BudgetSplit.Of([], 60, Today));

    [Fact]
    public void SameGoalTwice_Throws() =>
        Assert.Throws<ArgumentException>(() => BudgetSplit.Of([Goal(1, 3), Goal(1, 5)], 60, Today));

    [Fact]
    public void NegativeMinutes_Throw() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => BudgetSplit.Of([Goal(1, 3)], -1, Today));

    [Fact]
    public void GeneratedGoals_KeepTheRules()
    {
        var random = new Random(513);
        for (var run = 0; run < 5000; run++)
        {
            var goals = Generate(random);
            var minutes = random.Next(0, DailyBudget.MaxMinutes + 1);

            var split = BudgetSplit.Of(goals, minutes, Today);

            var sharing = goals.Where(goal => !goal.IsCompleted && (goal.ExamDay is null || goal.ExamDay > Today)).ToList();
            Assert.Equal(sharing.Count > 0 ? minutes : 0, split.Values.Sum());
            Assert.All(goals.Except(sharing), goal => Assert.Equal(0, split[goal.LearningGoalId]));
            if (minutes >= sharing.Count * StudyPlanner.Step)
            {
                Assert.All(sharing, goal => Assert.True(split[goal.LearningGoalId] >= StudyPlanner.Step));
            }

            var open = Math.Max(0, (minutes / StudyPlanner.Step) - sharing.Count);
            var sum = sharing.Sum(Weight);
            foreach (var one in sharing)
            {
                foreach (var other in sharing.Where(other => Weight(one) > Weight(other)))
                {
                    var (more, less) = (split[one.LearningGoalId], split[other.LearningGoalId]);
                    Assert.True(more >= less, $"Run {run}: {one} got {more}, {other} got {less}.");

                    var wholeStepAhead = open * (Weight(one) - Weight(other)) >= sum;
                    Assert.True(!wholeStepAhead || more > less, $"Run {run}: {one} and {other} both got {more}.");
                }
            }
        }
    }

    [Fact]
    public void GeneratedGoals_InAnyOrder_GetTheSame()
    {
        var random = new Random(513);
        for (var run = 0; run < 5000; run++)
        {
            var goals = Generate(random);
            var minutes = random.Next(0, DailyBudget.MaxMinutes + 1);
            var expected = Shares(goals, minutes);
            var shuffled = goals.ToArray();
            random.Shuffle(shuffled);

            var split = BudgetSplit.Of(shuffled, minutes, Today);

            Assert.Equal(expected, goals.Select(goal => split[goal.LearningGoalId]));
        }
    }

    private static GoalToShare[] Generate(Random random) =>
        [.. Enumerable.Range(1, random.Next(0, 9)).Select(id =>
            Goal(id, random.Next(4) == 0 ? Never : random.Next(-3, 60)) with { IsCompleted = random.Next(7) == 0 })];

    // the documented weight in thousandths, worked out apart from the code
    private static long Weight(GoalToShare goal) =>
        goal.ExamDay is { } exam ? 1000 + (7000 / (exam.DayNumber - Today.DayNumber)) : 1000;

    private static int[] Split(int minutes, params int[] daysToExam) =>
        Shares([.. daysToExam.Select((days, i) => Goal(i + 1, days))], minutes);

    private static int[] Shares(GoalToShare[] goals, int minutes)
    {
        var split = BudgetSplit.Of(goals, minutes, Today);
        return [.. goals.Select(goal => split[goal.LearningGoalId])];
    }

    private static GoalToShare Goal(int id, int daysToExam) =>
        new(new Guid(id, 0, 0, new byte[8]), daysToExam == Never ? null : Today.AddDays(daysToExam));
}