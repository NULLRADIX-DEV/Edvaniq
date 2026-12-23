using Edvaniq.Services.Planning.Domain;
using Edvaniq.SharedKernel;

namespace Edvaniq.Services.Planning.UnitTests;

// #375: what was done today stays, the open blocks come from the fresh plan, and every block keeps its id.
public class DayBlocksTests
{
    private const string Alice = "alice";

    private static readonly Guid Goal = new("00000000-0000-0000-0000-0000000000a0");
    private static readonly Guid A = new("00000000-0000-0000-0000-00000000000a");
    private static readonly Guid B = new("00000000-0000-0000-0000-00000000000b");
    private static readonly Guid C = new("00000000-0000-0000-0000-00000000000c");
    private static readonly DateOnly Today = new(2026, 11, 12);
    private static readonly DateTime Now = new(2026, 11, 12, 10, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void WithoutDoneBlocks_TheFreshPlanIsTheDay_AllOpen()
    {
        Block[] fresh = [new(A, 5, BlockKind.Review), new(B, 15), new(A, 10)];

        var day = DayBlocks.WithDone(Alice, Goal, Today, fresh, [], 30);

        Assert.Equal(fresh, day.Select(entry => entry.Block));
        Assert.All(day, entry => Assert.False(entry.Done));
        Assert.Equal(3, day.Select(entry => entry.Id).Distinct().Count());
    }

    // AC1: after the block the mastery went up, the fresh plan looks different, the done block is still there, done.
    [Fact]
    public void DoneBlock_Stays_WhenTheFreshPlanChanged()
    {
        var planned = DayBlocks.WithIds(Alice, Goal, Today, [new Block(A, 15), new Block(B, 15)]);
        var done = Done(planned[0]);

        var day = DayBlocks.WithDone(Alice, Goal, Today, [new Block(B, 15), new Block(C, 15)], [done], 30);

        Assert.Equal(new DayBlock(planned[0].Id, Goal, new Block(A, 15), Done: true), day[0]);
        Assert.Equal(new Block(B, 15), day[1].Block);
        Assert.False(day[1].Done);
        Assert.Equal(30, day.Sum(entry => entry.Block.Minutes));
    }

    // Two blocks of one topic, the second is done: exactly that one goes, the first keeps its id.
    [Fact]
    public void TwoBlocksOfOneTopic_TheDoneOneGoes_ByItsId()
    {
        Block[] fresh = [new(A, 15), new(B, 15), new(A, 15)];
        var planned = DayBlocks.WithIds(Alice, Goal, Today, fresh);

        var day = DayBlocks.WithDone(Alice, Goal, Today, fresh, [Done(planned[2])], 45);

        Assert.Equal([planned[2].Id, planned[0].Id, planned[1].Id], day.Select(entry => entry.Id));
        Assert.Equal([true, false, false], day.Select(entry => entry.Done));
    }

    // A done block whose id the fresh plan no longer has takes the first block of its topic and kind, so it isn't
    // planned twice.
    [Fact]
    public void DoneBlock_WithAnIdNoLongerPlanned_TakesTheSameTopicAndKind()
    {
        var done = DoneBlock.Create(Guid.NewGuid(), Alice, Goal, Today, new Block(A, 10), Now);

        var day = DayBlocks.WithDone(Alice, Goal, Today, [new Block(A, 5, BlockKind.Review), new Block(A, 15), new Block(B, 15)], [done], 60);

        Assert.Equal([new Block(A, 10), new Block(A, 5, BlockKind.Review), new Block(B, 15)], day.Select(entry => entry.Block));
    }

    // #1188: the finished review moved the mastery, so the fresh plan reviews another topic now.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ReviewDoneOrRunning_IsTheOnlyOne_WhenAnotherTopicIsHeavierNow(bool isDone)
    {
        var review = DayBlocks.WithIds(Alice, Goal, Today, [new Block(A, 5, BlockKind.Review)])[0];
        Block[] fresh = [new(B, 5, BlockKind.Review), new(B, 15), new(A, 10)];

        var day = Of(
            new GoalsDay(Today, [new GoalDay(Goal, fresh, 30)]),
            isDone ? [Done(review)] : [],
            isDone ? [] : [new StartedBlock(review.Id, Goal, review.Block)],
            30);

        Assert.Equal([new Block(A, 5, BlockKind.Review), new Block(B, 15), new Block(A, 10)], day.Select(entry => entry.Block));
        Assert.Equal(review with { Done = isDone }, day[0]);
    }

    // #1188: one goal's review never takes the place of another goal's.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ReviewDoneOrRunning_LeavesTheOtherGoalItsOwn(bool isDone)
    {
        var other = new Guid("00000000-0000-0000-0000-0000000000b0");
        var review = DayBlocks.WithIds(Alice, Goal, Today, [new Block(A, 5, BlockKind.Review)])[0];

        var day = Of(
            new GoalsDay(Today,
            [
                new GoalDay(other, [new Block(C, 5, BlockKind.Review), new Block(C, 10)], 15),
                new GoalDay(Goal, [new Block(B, 5, BlockKind.Review), new Block(B, 10)], 15),
            ]),
            isDone ? [Done(review)] : [],
            isDone ? [] : [new StartedBlock(review.Id, Goal, review.Block)],
            30);

        Assert.Equal(
            [(Goal, new Block(A, 5, BlockKind.Review)), (other, new Block(C, 5, BlockKind.Review)), (Goal, new Block(B, 10)), (other, new Block(C, 10))],
            day.Select(entry => (entry.LearningGoalId, entry.Block)));
    }

    // #1188: a review that has its own session stays next to the done one.
    [Fact]
    public void ReviewWithItsOwnSession_StaysNextToADoneOne()
    {
        var planned = DayBlocks.WithIds(Alice, Goal, Today, [new Block(A, 5, BlockKind.Review), new Block(B, 5, BlockKind.Review)]);
        Block[] fresh = [new(B, 5, BlockKind.Review), new(B, 15)];

        var day = Of(
            new GoalsDay(Today, [new GoalDay(Goal, fresh, 30)]),
            [Done(planned[0])],
            [new StartedBlock(planned[1].Id, Goal, planned[1].Block)],
            30);

        Assert.Equal([planned[0].Id, planned[1].Id], day.Take(2).Select(entry => entry.Id));
        Assert.Equal([true, false, false], day.Select(entry => entry.Done));
    }

    // Done and open together never go over the day's budget.
    [Fact]
    public void OpenBlocks_FillOnlyWhatTheBudgetLeaves()
    {
        var done = DoneBlock.Create(Guid.NewGuid(), Alice, Goal, Today, new Block(C, 20), Now);

        var day = DayBlocks.WithDone(Alice, Goal, Today, [new Block(A, 15), new Block(B, 15), new Block(A, 5)], [done], 40);

        Assert.Equal([new Block(C, 20), new Block(A, 15), new Block(A, 5)], day.Select(entry => entry.Block));
        Assert.Equal(40, day.Sum(entry => entry.Block.Minutes));
    }

    // #1232: the last learn block takes what is left, but never less than 5 minutes
    [Theory]
    [InlineData(35, 15)]
    [InlineData(27, 7)]
    [InlineData(25, 5)]
    [InlineData(24, null)]
    [InlineData(20, null)]
    [InlineData(10, null)]
    public void OpenLearnBlock_IsCutToTheRestOfTheDay(int budget, int? expected)
    {
        var done = DoneBlock.Create(Guid.NewGuid(), Alice, Goal, Today, new Block(C, 20), Now);
        Block[] fresh = [new(A, 15)];

        var open = DayBlocks.WithDone(Alice, Goal, Today, fresh, [done], budget).Where(entry => !entry.Done).ToList();

        Assert.Equal(expected, open.SingleOrDefault()?.Block.Minutes);
        Assert.All(open, entry => Assert.Equal(DayBlocks.WithIds(Alice, Goal, Today, fresh)[0].Id, entry.Id));
    }

    [Fact]
    public void Review_IsNeverCut()
    {
        var done = DoneBlock.Create(Guid.NewGuid(), Alice, Goal, Today, new Block(C, 15), Now);

        var day = DayBlocks.WithDone(Alice, Goal, Today, [new Block(A, 10, BlockKind.Review), new Block(B, 15)], [done], 20);

        Assert.Equal([new Block(C, 15), new Block(B, 5)], day.Select(entry => entry.Block));
    }

    // the time one goal can't use stays free, the other keeps to its share
    [Fact]
    public void CutBlock_StaysWithinTheShareOfItsGoal()
    {
        var other = Guid.NewGuid();
        var done = DoneBlock.Create(Guid.NewGuid(), Alice, Goal, Today, new Block(A, 15), Now);

        var day = Of(
            new GoalsDay(Today, [new GoalDay(Goal, [new Block(B, 15), new Block(A, 5)], 20), new GoalDay(other, [new Block(C, 15)], 20)]),
            [done],
            [],
            60);

        Assert.Equal(
            [(Goal, new Block(A, 15)), (Goal, new Block(B, 5)), (other, new Block(C, 15))],
            day.Select(entry => (entry.LearningGoalId, entry.Block)));
    }

    // the fresh plan still has the block, with other minutes than its session
    [Theory]
    [InlineData(5)]
    [InlineData(15)]
    public void StartedBlock_KeepsTheMinutesOfItsSession(int minutes)
    {
        Block[] fresh = [new(A, 10), new(B, 15)];
        var id = DayBlocks.WithIds(Alice, Goal, Today, fresh)[0].Id;

        var day = Of(
            new GoalsDay(Today, [new GoalDay(Goal, fresh, 25)]), [], [new StartedBlock(id, Goal, new Block(A, minutes))], 25);

        Assert.Equal([(id, new Block(A, minutes)), (day[1].Id, new Block(B, Math.Min(15, 25 - minutes)))], day.Select(entry => (entry.Id, entry.Block)));
    }

    [Fact]
    public void TwoDoneAndOneStarted_LeaveTheRestToTheOpenBlocks()
    {
        var (d, e) = (Guid.NewGuid(), Guid.NewGuid());
        var planned = DayBlocks.WithIds(Alice, Goal, Today, [new Block(A, 5, BlockKind.Review), new Block(A, 15), new Block(B, 15), new Block(C, 10)]);
        Block[] fresh = [new(B, 5, BlockKind.Review), new(d, 15), new(B, 10), new(e, 15)];

        var day = Of(
            new GoalsDay(Today, [new GoalDay(Goal, fresh, 45)]),
            [Done(planned[0]), Done(planned[1])],
            [new StartedBlock(planned[2].Id, Goal, planned[2].Block)],
            45);

        Assert.Equal(
            [planned[0].Block, planned[1].Block, planned[2].Block, new Block(d, 10)],
            day.Select(entry => entry.Block));
        Assert.Equal([true, true, false, false], day.Select(entry => entry.Done));
    }

    // someone lowers the budget after learning more than that
    [Fact]
    public void DoneBlocksOverTheBudget_Stay_AndNothingOpenComesOnTop()
    {
        var done = DoneBlock.Create(Guid.NewGuid(), Alice, Goal, Today, new Block(C, 30), Now);

        var day = DayBlocks.WithDone(Alice, Goal, Today, [new Block(A, 15)], [done], 20);

        Assert.Equal([new Block(C, 30)], day.Select(entry => entry.Block));
    }

    // two goals, some blocks done and maybe one started, all from the real planner
    [Fact]
    public void AnyDay_StaysWithinBudgetAndShares_AndUntouchedIsThePlanOfEachGoal()
    {
        var random = new Random(1232);
        for (var run = 0; run < 1000; run++)
        {
            var shares = new[] { 5 * random.Next(2, 10), 5 * random.Next(2, 10) };
            var budget = shares.Sum();
            var goals = shares.Select(_ => Guid.NewGuid()).ToList();
            var topics = goals
                .Select(_ => Enumerable.Range(0, random.Next(2, 7)).Select(_ => (Id: Guid.NewGuid(), Size: random.Next(1, 6), Mastery: random.Next(5, 90))).ToList())
                .ToList();
            Dictionary<Guid, TopicStanding> Standings() =>
                topics.SelectMany(list => list).ToDictionary(topic => topic.Id, topic => new TopicStanding(topic.Mastery, TopicState.Building));
            GoalsDay Candidates() => new(Today, [.. goals.Select((goal, index) => new GoalDay(goal, PlanOf(topics[index], shares[index]).Candidates, shares[index]))]);

            var planned = Of(Candidates(), [], [], budget, Standings());
            Assert.All(goals.Select((goal, index) => (goal, index)), entry => Assert.Equal(
                PlanOf(topics[entry.index], shares[entry.index]).Days[0].Blocks,
                planned.Where(block => block.LearningGoalId == entry.goal).Select(block => block.Block)));

            var touched = planned.OrderBy(_ => random.Next()).Take(random.Next(1, 4)).ToList();
            var started = random.Next(2) == 0 ? [] : touched.Take(1).Select(entry => new StartedBlock(entry.Id, entry.LearningGoalId, entry.Block)).ToList();
            var done = touched.Skip(started.Count)
                .Select(entry => DoneBlock.Create(entry.Id, Alice, entry.LearningGoalId, Today, entry.Block, Now)).ToList();
            topics = [.. topics.Select(list => list
                .Select(topic => touched.Any(entry => entry.Block.TopicId == topic.Id) ? topic with { Mastery = topic.Mastery + 10 } : topic).ToList())];

            var day = Of(Candidates(), done, started, budget, Standings());

            Assert.InRange(day.Sum(entry => entry.Block.Minutes), 0, budget);
            Assert.All(goals.Zip(shares), goal =>
                Assert.InRange(day.Where(entry => entry.LearningGoalId == goal.First).Sum(entry => entry.Block.Minutes), 0, goal.Second));
            Assert.All(day, entry => Assert.InRange(entry.Block.Minutes, StudyPlanner.Step, int.MaxValue));
            Assert.All(touched, entry => Assert.Equal(entry.Block, day.Single(other => other.Id == entry.Id).Block));
        }
    }

    // Blocks of another day don't count today.
    [Fact]
    public void DoneBlocksOfAnotherDay_DoNotCount()
    {
        var yesterday = DoneBlock.Create(Guid.NewGuid(), Alice, Goal, Today.AddDays(-1), new Block(A, 15), Now);

        var day = DayBlocks.WithDone(Alice, Goal, Today, [new Block(A, 15)], [yesterday], 30);

        Assert.False(Assert.Single(day).Done);
    }

    // The same input gives the same ids, another day, user or goal other ones.
    [Fact]
    public void Ids_AreStable_AndDifferPerDayUserAndGoal()
    {
        Block[] fresh = [new(A, 15)];
        var id = DayBlocks.WithIds(Alice, Goal, Today, fresh)[0].Id;

        Assert.Equal(id, DayBlocks.WithIds(Alice, Goal, Today, fresh)[0].Id);
        Assert.NotEqual(id, DayBlocks.WithIds(Alice, Goal, Today.AddDays(1), fresh)[0].Id);
        Assert.NotEqual(id, DayBlocks.WithIds("bob", Goal, Today, fresh)[0].Id);
        Assert.NotEqual(id, DayBlocks.WithIds(Alice, Guid.NewGuid(), Today, fresh)[0].Id);
        Assert.NotEqual(id, DayBlocks.WithIds(Alice, Goal, Today, [new Block(A, 15, BlockKind.Review)])[0].Id);
    }

    // A session from 03:59 to 04:10 finishes the block planned for the study day before, so it counts there and takes
    // nothing from the new day's budget.
    [Fact]
    public void BlockFinishedAfterTheDayBoundary_BelongsToTheDayItWasPlannedFor()
    {
        var started = new DateTime(2026, 11, 12, 2, 59, 0, DateTimeKind.Utc);
        var finished = new DateTime(2026, 11, 12, 3, 10, 0, DateTimeKind.Utc);
        var plannedFor = StudyDay.Of(started);
        var newDay = StudyDay.Of(finished);
        Assert.Equal(plannedFor.AddDays(1), newDay);
        var planned = DayBlocks.WithIds(Alice, Goal, plannedFor, [new Block(A, 15)]);

        var done = DoneBlock.Create(planned[0].Id, Alice, Goal, plannedFor, planned[0].Block, finished);

        Assert.Equal(plannedFor, done.StudyDay);
        Assert.True(Assert.Single(DayBlocks.WithDone(Alice, Goal, plannedFor, [new Block(A, 15)], [done], 15)).Done);
        Assert.False(Assert.Single(DayBlocks.WithDone(Alice, Goal, newDay, [new Block(A, 15)], [done], 15)).Done);
    }

    private static StudyPlan PlanOf(IEnumerable<(Guid Id, int Size, int Mastery)> topics, int minutes) =>
        StudyPlanner.Plan([.. topics.Select(topic => new TopicToPlan(topic.Id, topic.Size, topic.Mastery))], _ => minutes, Today, Today.AddDays(14));

    // without standings every topic is new, so the order is the one given
    private static IReadOnlyList<DayBlock> Of(
        GoalsDay day,
        IReadOnlyList<DoneBlock> done,
        IReadOnlyList<StartedBlock> started,
        int budget,
        IReadOnlyDictionary<Guid, TopicStanding>? standings = null) =>
        DayBlocks.Today(
            Alice,
            day.StudyDay,
            [.. day.Goals.Select(goal => new GoalCandidates(goal, ExamDay: null))],
            standings ?? new Dictionary<Guid, TopicStanding>(),
            done,
            started,
            budget);

    private static DoneBlock Done(DayBlock planned) =>
        DoneBlock.Create(planned.Id, Alice, Goal, Today, planned.Block, Now);
}