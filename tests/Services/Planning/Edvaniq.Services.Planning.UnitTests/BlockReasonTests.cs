using Edvaniq.Services.Planning.Application;
using Edvaniq.Services.Planning.Domain;

namespace Edvaniq.Services.Planning.UnitTests;

// #528: every open block says why it is there, in the words of the priority rule
public class BlockReasonTests
{
    private static readonly DateOnly Today = new(2026, 11, 16);

    private readonly PlanWorld world = new();

    [Theory]
    [InlineData(BlockKind.Review, TopicState.Weakness, 1, BlockReasonKind.Due, null)]
    [InlineData(BlockKind.Learn, TopicState.Weakness, 1, BlockReasonKind.Weakness, null)]
    [InlineData(BlockKind.Learn, TopicState.New, 1, BlockReasonKind.New, null)]
    [InlineData(BlockKind.Learn, TopicState.Building, 1, BlockReasonKind.Exam, 1)]
    [InlineData(BlockKind.Learn, TopicState.Building, 7, BlockReasonKind.Exam, 7)]
    [InlineData(BlockKind.Learn, TopicState.Building, 8, BlockReasonKind.Continue, null)]
    [InlineData(BlockKind.Learn, TopicState.Secure, null, BlockReasonKind.Continue, null)]
    [InlineData(BlockKind.Learn, null, null, BlockReasonKind.Continue, null)]
    public void EachKind_HasItsReason(BlockKind kind, TopicState? state, int? examIn, BlockReasonKind reason, int? daysToExam)
    {
        var block = BlockOf(kind);
        var standings = new Dictionary<Guid, TopicStanding> { [block.Block.TopicId] = new(60, state) };

        Assert.Equal(new BlockReason(reason, daysToExam), BlockReasons.Of(block, standings, examIn is { } days ? Today.AddDays(days) : null, Today));
    }

    [Fact]
    public void ATopicLearningEngineHasNotHeardOf_IsNew() =>
        Assert.Equal(new BlockReason(BlockReasonKind.New), BlockReasons.Of(BlockOf(BlockKind.Learn), new Dictionary<Guid, TopicStanding>(), null, Today));

    [Fact]
    public void ADoneBlock_HasNone()
    {
        var block = BlockOf(BlockKind.Review) with { Done = true };

        Assert.Null(BlockReasons.Of(block, new Dictionary<Guid, TopicStanding>(), null, Today));
    }

    // the plan takes every topic as new then, the user would read something wrong
    [Fact]
    public async Task WithoutLearningEngine_OnlyTheReviewKeepsItsReason()
    {
        var goal = world.AddGoal("Bio");
        world.AddTopic(goal, 60);
        var review = (await WeekAsync()).Today.Blocks.Single(block => block.Block.Kind == BlockKind.Review);
        world.Started.Add(new StartedBlock(review.Id, goal, review.Block));
        world.Standings = null;
        world.Kept = KeptPlan.None;

        var today = (await WeekAsync()).Today;

        Assert.False(today.MasteryAvailable);
        Assert.Contains(today.Blocks, block => block.Block.Kind == BlockKind.Learn);
        Assert.Equal((review.Id, new BlockReason(BlockReasonKind.Due)), Assert.Single(today.Reasons.Select(entry => (entry.Key, entry.Value))));
    }

    [Fact]
    public async Task ANewPlan_BringsTheNewReason()
    {
        var topic = world.AddTopic(world.AddGoal("Bio"), 20, TopicState.Weakness);
        Assert.Equal(BlockReasonKind.Weakness, await LearnReasonAsync());

        world.Standings![topic] = new(60, TopicState.Building);

        Assert.Equal(BlockReasonKind.Continue, await LearnReasonAsync());

        async Task<BlockReasonKind> LearnReasonAsync()
        {
            var today = (await WeekAsync()).Today;
            return today.Blocks.Where(block => block.Block.Kind == BlockKind.Learn).Select(block => today.Reasons[block.Id].Kind).Distinct().Single();
        }
    }

    // the user would read something else than when the block was planned
    [Fact]
    public async Task AKeptBlock_KeepsItsReason_EvenDoneOrDuringAnOutage()
    {
        var goal = world.AddGoal("Bio");
        var topic = world.AddTopic(goal, 20, TopicState.Weakness);
        var first = await WeekAsync();
        world.Now = world.Now.AddDays(1);
        world.Standings![topic] = new(60, TopicState.Building);
        var kept = await WeekAsync();
        world.Finish(kept.Today.Blocks.First(block => block.Block.Kind == BlockKind.Learn));
        var done = await WeekAsync();
        world.Standings = null;
        var outage = await WeekAsync();

        Assert.Contains(first.Days[1].Reasons.Values, reason => reason.Kind == BlockReasonKind.Weakness);
        Assert.All([kept, done, outage], week => Assert.Equal(first.Days[1].Reasons, week.Today.Reasons));
        Assert.Contains(done.Today.Blocks, block => block.Done);
    }

    [Theory]
    [InlineData(3, 3)]
    [InlineData(7, 7)]
    [InlineData(8, null)]
    [InlineData(0, null)]
    [InlineData(null, null)]
    public void AKeptExam_IsOnlyAReason_WhileItIsNear(int? examIn, int? daysToExam)
    {
        DateOnly? exam = examIn is { } days ? Today.AddDays(days) : null;

        Assert.Equal(daysToExam is null ? null : new BlockReason(BlockReasonKind.Exam, daysToExam), BlockReasons.Of(BlockReasonKind.Exam, exam, Today));
    }

    // a gap of 30 beats one of 58 only when it counts twice
    [Theory]
    [InlineData(7, BlockReasonKind.Exam, true)]
    [InlineData(8, BlockReasonKind.Continue, false)]
    public async Task AnExam_IsTheReason_OnceItCountsTwice(int examIn, BlockReasonKind reason, bool first)
    {
        var (exam, free) = (world.AddGoal("Mathe", Today.AddDays(examIn)), world.AddGoal("Bio"));
        world.AddTopic(exam, 70);
        world.AddTopic(free, 42);

        var today = (await WeekAsync()).Today;
        var learn = today.Blocks.Where(block => block.Block.Kind == BlockKind.Learn).ToList();

        Assert.Equal(first ? exam : free, learn[0].LearningGoalId);
        Assert.Equal(reason, today.Reasons[learn.First(block => block.LearningGoalId == exam).Id].Kind);
    }

    [Fact]
    public async Task OnALaterDay_TheExamIsAsFarAwayAsOnThatDay()
    {
        world.AddTopic(world.AddGoal("Mathe", Today.AddDays(9)));

        var week = await WeekAsync();

        int?[] expected = [null, null, 7, 6, 5, 4, 3];
        Assert.Equal(expected, week.Days.Select(day => day.Reasons.Values.Select(reason => reason.DaysToExam).Max()));
    }

    // Written down here on purpose, a changed rule has to change this test and the docs too.
    [Fact]
    public async Task ReasonsOfToday_FollowThePriorityRule_AndNoOpenBlockIsWithout()
    {
        BlockReasonKind[][] order = [[BlockReasonKind.Due], [BlockReasonKind.Weakness], [BlockReasonKind.New], [BlockReasonKind.Exam, BlockReasonKind.Continue]];
        var seen = new Dictionary<BlockReasonKind, int>();
        var mixedDays = 0;
        for (var seed = 0; seed < 400; seed++)
        {
            var week = await RandomWorld(new Random(seed)).Plans().WeekAsync(TestContext.Current.CancellationToken);

            foreach (var day in week.Days)
            {
                Assert.Equal(day.Blocks.Where(block => !block.Done).Select(block => block.Id), day.Blocks.Select(block => block.Id).Where(day.Reasons.ContainsKey));
            }

            var kinds = week.Today.Blocks.Where(block => !block.Done).Select(block => week.Today.Reasons[block.Id].Kind).ToList();
            var places = kinds.Select(kind => Array.FindIndex(order, stage => stage.Contains(kind))).ToList();
            Assert.True(places.SequenceEqual(places.Order()), $"seed {seed}: {string.Join(", ", kinds)}");
            mixedDays += places.Distinct().Count() > 2 ? 1 : 0;
            kinds.ForEach(kind => seen[kind] = seen.GetValueOrDefault(kind) + 1);
        }

        Assert.Equal(Enum.GetValues<BlockReasonKind>(), seen.Keys.Order());
        Assert.True(mixedDays > 50, $"only {mixedDays} days with three stages");
    }

    private static PlanWorld RandomWorld(Random random)
    {
        var world = new PlanWorld { Default = DailyBudget.Uniform(random.Next(1, 25) * 5) };
        for (var goal = random.Next(1, 4); goal > 0; goal--)
        {
            var id = world.AddGoal($"Ziel {goal}", random.Next(3) == 0 ? null : Today.AddDays(random.Next(1, 20)));
            for (var topic = random.Next(1, 6); topic > 0; topic--)
            {
                world.AddTopic(id, random.Next(0, 100), (TopicState)random.Next(4));
            }
        }

        return world;
    }

    private static DayBlock BlockOf(BlockKind kind) => new(Guid.NewGuid(), Guid.NewGuid(), new Block(Guid.NewGuid(), 15, kind), Done: false);

    private Task<WeekPlanResult> WeekAsync() => world.Plans().WeekAsync(TestContext.Current.CancellationToken);
}