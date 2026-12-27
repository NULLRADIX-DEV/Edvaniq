using Edvaniq.Services.Planning.Domain;

namespace Edvaniq.Services.Planning.UnitTests;

// #462: the priority rule fills today, from the planner to the blocks of the day
public class DayByRuleTests
{
    private const string Alice = "alice";

    private static readonly DateTime Now = new(2026, 11, 16, 10, 0, 0, DateTimeKind.Utc);
    private static readonly DateOnly Today = new(2026, 11, 16);

    private static readonly Guid First = Topic(1, 1);
    private static readonly Guid Second = Topic(1, 2);
    private static readonly Guid Third = Topic(1, 3);

    // A91, the material has the new topic first
    [Theory]
    [InlineData(35, "review 1.2:5, learn 1.2:15, learn 1.1:15")]
    [InlineData(20, "review 1.2:5, learn 1.2:15")]
    public void Day_HasDueReviewThenWeaknessThenNewTopic_UntilTheBudgetIsFull(int minutes, string expected)
    {
        var day = new Day(minutes, Goal(1, First, Second)) { Standings = { [Second] = Weak(20) } };

        Assert.Equal(expected, Text(day.Blocks()));
    }

    [Fact]
    public void Weakness_ComesBeforeTheNewTopicOfAnotherGoal()
    {
        var weak = Topic(2, 1);
        var goals = new[] { Goal(1, First) with { ExamDay = Today.AddDays(5) }, Goal(2, weak) };
        var day = new Day(45, goals) { Standings = { [weak] = Weak(20) } };

        var learn = day.Blocks().Where(block => block.Block.Kind == BlockKind.Learn).Select(block => block.Block.TopicId).Distinct();
        Assert.Equal([weak, First], learn);
    }

    [Fact]
    public void NewTopics_ComeInTheOrderOfTheMaterial_WhateverTheirSize()
    {
        var goal = Goal(1, First, Second, Third) with { Sizes = new Dictionary<Guid, int> { [First] = 1, [Second] = 2, [Third] = 5 } };

        Assert.Equal([First, Second], new Day(30, goal).Blocks().Select(block => block.Block.TopicId));
    }

    // its share of the week rounds to nothing
    [Fact]
    public void SmallWeakness_StillComesBeforeTheNewTopic()
    {
        var goal = Goal(1, First, Second) with { ExamDay = Today.AddDays(3), Sizes = new Dictionary<Guid, int> { [First] = 100, [Second] = 1 } };
        var day = new Day(30, goal) { Standings = { [Second] = Weak(45) } };

        Assert.Equal("review 1.2:5, learn 1.2:5, learn 1.1:15, learn 1.1:5", Text(day.Blocks()));
    }

    // the rule itself picks nothing below 5 minutes
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void BudgetBelowOneStep_IsNotEmpty(int minutes)
    {
        var introduced = new Day(minutes, Goal(1, First, Second)) { Standings = { [Second] = Weak(20) } };

        Assert.Equal($"learn 1.1:{minutes}", Text(new Day(minutes, Goal(1, First, Second)).Blocks()));
        Assert.Equal($"review 1.2:{minutes}", Text(introduced.Blocks()));
    }

    // a block that fits whole stays, one that would have to be cut doesn't
    [Theory]
    [InlineData(2, 1)]
    [InlineData(5, 0)]
    public void RestBelowOneStep_KeepsABlockThatFits(int minutes, int open)
    {
        var done = DoneBlock.Create(Guid.NewGuid(), Alice, Id(1), Today, new Block(First, 15), Now);

        var day = DayBlocks.WithDone(Alice, Id(1), Today, [new Block(Second, minutes)], [done], 17);

        Assert.Equal(open, day.Count(block => !block.Done));
    }

    [Theory]
    [InlineData(11)]
    [InlineData(17)]
    [InlineData(34)]
    public void MinutesBesideTheSteps_AreInTheFirstBlock(int minutes)
    {
        var blocks = new Day(minutes, Goal(1, First)).Blocks();

        Assert.Equal(minutes, blocks.Sum(block => block.Block.Minutes));
        Assert.All(blocks, block => Assert.InRange(block.Block.Minutes, StudyPlanner.Step, StudyPlanner.BlockMinutes));
    }

    // the first topic ever is learned, no review and no final phase in the middle of that day
    [Theory]
    [InlineData(null)]
    [InlineData(2)]
    public void FirstTopicLearned_LeavesTheOtherNewTopicsOfToday(int? daysToExam)
    {
        var goal = Goal(1, First, Second, Third) with { ExamDay = daysToExam is { } days ? Today.AddDays(days) : null };
        var day = new Day(45, goal);
        var before = day.Blocks();
        Assert.Equal([First, Second, Third], before.Select(block => block.Block.TopicId));

        day.Finish(before[0], new TopicStanding(60, TopicState.Building));

        var after = day.Blocks();
        Assert.Equal(before.Select(block => block.Id), after.Select(block => block.Id));
        Assert.All(after, block => Assert.Equal(BlockKind.Learn, block.Block.Kind));
    }

    // introduced long ago, learning it again doesn't let new topics into the final phase
    [Fact]
    public void KnownTopicLearnedAfterItsReview_KeepsNewTopicsOutOfTheFinalPhase()
    {
        var day = new Day(30, Goal(1, First, Second) with { ExamDay = Today.AddDays(2) }) { Standings = { [First] = Weak(20) } };

        day.Finish(day.Blocks()[0]);
        day.Finish(day.Blocks()[1]);

        Assert.DoesNotContain(day.Blocks(), block => block.Block.TopicId == Second);
    }

    // the smoke test of the deploy waits for this after one right answer outside of a session
    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(8)]
    public void RightAnswerOnTheFirstTopic_GivesItLessTimeOrALaterPlace(int topics)
    {
        for (var mastery = 57; mastery <= 67; mastery++)
        {
            var day = new Day(30, Goal(1, [.. Enumerable.Range(1, topics).Select(topic => Topic(1, topic))]));
            var before = Learn(day.Blocks());
            Assert.Equal(First, before[0].TopicId);

            day.Standings[First] = new TopicStanding(mastery, TopicState.Building);

            var after = Learn(day.Blocks());
            Assert.NotEmpty(after);
            Assert.True(after[0].TopicId != First || Minutes(after) < Minutes(before), $"mastery {mastery}: {after.Count} blocks, the topic didn't move back");
        }

        static List<Block> Learn(IEnumerable<DayBlock> blocks) => [.. blocks.Select(block => block.Block).Where(block => block.Kind == BlockKind.Learn)];
        static int Minutes(List<Block> blocks) => blocks.Where(block => block.TopicId == First).Sum(block => block.Minutes);
    }

    // the event flow tests compare the same after a session
    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(8)]
    public void HigherMasteryAfterASession_NeverGivesTheTopicMoreTime(int topics)
    {
        var goal = Goal(1, [.. Enumerable.Range(1, topics).Select(topic => Topic(1, topic))]) with { IntroducedToday = new HashSet<Guid> { First } };
        for (var mastery = 51; mastery <= 100; mastery++)
        {
            var state = mastery >= 80 ? TopicState.Secure : TopicState.Building;
            Assert.All(
                new[] { TopicState.New, state },
                old => Assert.True(LearnOf(new TopicStanding(mastery, state)) <= LearnOf(new TopicStanding(50, old)), $"mastery {mastery}, was {old}"));
        }

        int LearnOf(TopicStanding standing) => GoalsPlanner
            .Week([goal], new Dictionary<Guid, TopicStanding> { [First] = standing }, DailyBudget.Uniform(30), Now)
            .Plan.Today.Blocks.Where(block => block.Kind == BlockKind.Learn && block.TopicId == First).Sum(block => block.Minutes);
    }

    [Fact]
    public void StartedBlock_StaysFirst_AndTheRuleFillsTheRest()
    {
        var day = new Day(35, Goal(1, First, Second)) { Standings = { [Second] = Weak(20) } };
        var started = day.Blocks()[2];
        day.Started.Add(new StartedBlock(started.Id, started.LearningGoalId, started.Block));

        Assert.Equal("learn 1.1:15, review 1.2:5, learn 1.2:15", Text(day.Blocks()));
    }

    // AC3, any day finished block by block with the mastery as it was
    [Fact]
    public void AnyDay_BlockByBlock_LosesNoShownBlock_AndReachesTheGoalWithTheLast()
    {
        for (var run = 0; run < 1000; run++)
        {
            var day = RandomDay(new Random(462 + run));
            var blocks = day.Blocks();
            var ids = blocks.Select(block => block.Id).ToHashSet();
            Assert.NotEmpty(blocks);
            Assert.True(ids.Count == blocks.Count, $"run {run}: an id twice");

            for (var step = 0; step < ids.Count; step++)
            {
                Assert.True(DailyGoal.Of(blocks) == DailyGoalState.Open, $"run {run}: reached after {step} of {ids.Count} blocks");
                var next = blocks.First(block => !block.Done);
                Assert.Equal(next.Id, NextBlock.Of(blocks, new HashSet<Guid>())?.Id);

                day.Finish(next);
                blocks = day.Blocks();

                Assert.True(ids.SetEquals(blocks.Select(block => block.Id)), $"run {run}: other blocks after step {step}");
                Assert.True(blocks.Sum(block => block.Block.Minutes) == day.Minutes, $"run {run}: the day is not the budget");
            }

            Assert.True(DailyGoal.Of(blocks) == DailyGoalState.Reached, $"run {run}: not reached");
        }
    }

    // the mastery moves with every block, open blocks may change then
    [Fact]
    public void AnyDay_WithMovingMastery_NeverGoesOverTheBudget_AndEnds()
    {
        for (var run = 0; run < 1000; run++)
        {
            var random = new Random(4620 + run);
            var day = RandomDay(random);
            for (var step = 0; day.Blocks().FirstOrDefault(block => !block.Done) is { } next; step++)
            {
                Assert.True(step < 60, $"run {run}: the day never ends");
                day.Finish(next, Standing(random.Next(101)));
                Assert.True(day.Blocks().Sum(block => block.Block.Minutes) <= day.Minutes, $"run {run}: over the budget");
            }
        }
    }

    private static Day RandomDay(Random random)
    {
        var goals = Enumerable.Range(1, random.Next(1, 4)).Select(goal =>
        {
            Guid[] topics = [.. Enumerable.Range(1, random.Next(1, 9)).Select(topic => Topic(goal, topic))];
            return Goal(goal, topics) with
            {
                ExamDay = random.Next(2) == 0 ? null : Today.AddDays(random.Next(1, 30)),
                Sizes = topics.ToDictionary(topic => topic, _ => random.Next(1, 5)),
            };
        }).ToArray();
        var day = new Day(random.Next(4) == 0 ? random.Next(1, 30) : 5 * random.Next(1, 19), goals);
        foreach (var goal in goals.Where(_ => random.Next(4) > 0))
        {
            foreach (var topic in goal.TopicIds.Where(_ => random.Next(3) > 0))
            {
                day.Standings[topic] = Standing(random.Next(100));
            }
        }

        return day;
    }

    private static TopicStanding Weak(int mastery) => new(mastery, TopicState.Weakness);

    private static TopicStanding Standing(int mastery) =>
        new(mastery, mastery % 3 == 0 ? TopicState.Weakness : mastery % 3 == 1 ? TopicState.Building : TopicState.Secure);

    private static Guid Id(int goal) => new(goal, 0, 0, new byte[8]);

    private static Guid Topic(int goal, int number) => new(goal, (short)number, 0, new byte[8]);

    private static GoalToPlan Goal(int id, params Guid[] topics) => new(Id(id), ExamDay: null, topics);

    private static string Text(IEnumerable<DayBlock> blocks) => string.Join(", ", blocks.Select(block =>
        $"{block.Block.Kind.ToString().ToLowerInvariant()} {block.Block.TopicId.ToByteArray()[0]}.{block.Block.TopicId.ToByteArray()[4]}:{block.Block.Minutes}"));

    private sealed class Day(int minutes, params GoalToPlan[] goals)
    {
        private readonly List<DoneBlock> done = [];

        public int Minutes => minutes;

        public Dictionary<Guid, TopicStanding> Standings { get; } = [];

        public List<StartedBlock> Started { get; } = [];

        public void Finish(DayBlock block, TopicStanding? standing = null)
        {
            done.Add(DoneBlock.Create(block.Id, Alice, block.LearningGoalId, Today, block.Block, Now.AddMinutes(done.Count)));
            if (standing is not null)
            {
                Standings[block.Block.TopicId] = standing;
            }
        }

        public IReadOnlyList<DayBlock> Blocks()
        {
            var planned = goals.Select(goal => goal with { IntroducedToday = DayBlocks.IntroducedToday(goal.LearningGoalId, Today, done) }).ToList();
            var week = GoalsPlanner.Week(planned, Standings, DailyBudget.Uniform(minutes), Now);
            return DayBlocks.Today(Alice, Today, week.Candidates, Standings, done, Started, minutes);
        }
    }
}