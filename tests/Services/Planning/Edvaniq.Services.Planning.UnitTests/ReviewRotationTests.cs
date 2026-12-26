using Edvaniq.Services.Planning.Domain;

namespace Edvaniq.Services.Planning.UnitTests;

// #1357: planned anew every day, the topics take turns with their reviews
public class ReviewRotationTests
{
    private const int Days = 28;

    private static readonly DateTime Start = new(2026, 11, 16, 10, 0, 0, DateTimeKind.Utc);

    private readonly PlanWorld world = new() { Now = Start };

    [Theory]
    [InlineData("")]
    [InlineData("0")]
    [InlineData("3 4 5 11 20")]
    [InlineData("1 3 5 7 9 11 13 15 17 19 21 23 25 27")]
    public async Task EveryTopicComes_WeakOnesMoreOften_NeverTwiceInARow(string missed)
    {
        var goal = world.AddGoal("Bio");
        var weak = world.AddTopic(goal, 30, TopicState.Weakness);
        var building = world.AddTopic(goal, 60, TopicState.Building);
        var secure = world.AddTopic(goal, 90, TopicState.Secure);

        var reviews = await RunAsync(goal, Days, Missed(missed));

        Assert.All(reviews.Zip(reviews.Skip(1)), pair => Assert.NotEqual(pair.First, pair.Second));
        var strong = Count(reviews, secure);
        Assert.InRange(strong, 1, Math.Min(Count(reviews, weak), Count(reviews, building)) - 1);
    }

    // the strength isn't due yet on the second day in a row
    [Fact]
    public async Task OneWeakAndOneSecure_GoTwoToOne()
    {
        var goal = world.AddGoal("Bio");
        var weak = world.AddTopic(goal, 30, TopicState.Weakness);
        var secure = world.AddTopic(goal, 90, TopicState.Secure);

        var reviews = await RunAsync(goal, 14);

        Assert.Equal("WSWWSWWSWWSWWS", string.Concat(reviews.Select(topic => topic == weak ? 'W' : 'S')));
        Assert.Equal(5, Count(reviews, secure));
    }

    [Fact]
    public async Task MoreTopicsThanDaysInTheWeek_AllCome()
    {
        var goal = world.AddGoal("Bio");
        var weak = Enumerable.Range(0, 5).Select(_ => world.AddTopic(goal, 30, TopicState.Weakness)).ToList();
        var secure = Enumerable.Range(0, 5).Select(_ => world.AddTopic(goal, 90, TopicState.Secure)).ToList();

        await RunAsync(goal, 14);

        var reviews = await RunAsync(goal, Days);

        Assert.True(secure.Min(topic => Count(reviews, topic)) >= 1);
        Assert.True(weak.Min(topic => Count(reviews, topic)) > secure.Max(topic => Count(reviews, topic)));
    }

    // the old ones keep their turns
    [Fact]
    public async Task ANewTopicEveryDay_DoesNotPushTheOthersOut()
    {
        var goal = world.AddGoal("Bio");
        List<Guid> old =
        [
            world.AddTopic(goal, 30, TopicState.Weakness),
            world.AddTopic(goal, 60, TopicState.Building),
            world.AddTopic(goal, 90, TopicState.Secure),
        ];
        await RunAsync(goal, 7);

        var reviews = await RunAsync(goal, 14, introduce: _ => 1);

        Assert.All(old, topic => Assert.True(Count(reviews, topic) >= 1, "An old topic is gone."));
        Assert.True(reviews.Distinct().Count() > old.Count + 3, "The new topics wait.");
    }

    [Fact]
    public async Task FiveNewTopicsAtOnce_ComeSoon_ThenTheOthersAgain()
    {
        var goal = world.AddGoal("Bio");
        List<Guid> old = [world.AddTopic(goal, 60), world.AddTopic(goal, 60), world.AddTopic(goal, 60)];
        await RunAsync(goal, 6);

        var reviews = await RunAsync(goal, 11, introduce: day => day == 0 ? 5 : 0);

        Assert.Equal(8, reviews.Distinct().Count());
        Assert.All(old, topic => Assert.Contains(topic, reviews.Skip(1)));
    }

    // they share the budget, each has its own turns
    [Theory]
    [InlineData("")]
    [InlineData("2 3 9")]
    public async Task TwoGoals_RotateOnTheirOwn(string missed)
    {
        List<Guid> goals = [world.AddGoal("Mathe", DateOnly.FromDateTime(Start).AddDays(40)), world.AddGoal("Bio")];
        foreach (var goal in goals)
        {
            world.AddTopic(goal, 30, TopicState.Weakness);
            world.AddTopic(goal, 60, TopicState.Building);
            world.AddTopic(goal, 90, TopicState.Secure);
        }

        var skipped = Missed(missed);
        var reviews = goals.ToDictionary(goal => goal, _ => new List<Guid>());
        for (var day = 0; day < Days; day++)
        {
            var blocks = await TodayAsync();
            Assert.Equal(30, blocks.Sum(block => block.Block.Minutes));
            if (!skipped.Contains(day))
            {
                foreach (var block in blocks)
                {
                    world.Finish(block);
                }

                goals.ForEach(goal => reviews[goal].Add(ReviewOf(blocks, goal)));
            }

            world.Now = world.Now.AddDays(1);
        }

        foreach (var goal in goals)
        {
            var topics = world.Topics.Where(topic => topic.LearningGoalId == goal).Select(topic => Count(reviews[goal], topic.TopicId)).ToList();
            Assert.All(reviews[goal].Zip(reviews[goal].Skip(1)), pair => Assert.NotEqual(pair.First, pair.Second));
            Assert.InRange(topics[2], 1, Math.Min(topics[0], topics[1]) - 1);
        }
    }

    [Fact]
    public async Task MissedDay_CountsForNobody_AndComesAfterTheKeptOne()
    {
        var goal = world.AddGoal("Bio");
        world.AddTopic(goal, 30);
        world.AddTopic(goal, 60);
        await RunAsync(goal, 3);
        var planned = ReviewOf(await TodayAsync(), goal);

        world.Now = world.Now.AddDays(1);
        var week = await world.Plans().WeekAsync(TestContext.Current.CancellationToken);

        Assert.NotEqual(planned, ReviewOf(week.Days[0].Blocks, goal));
        Assert.Equal(planned, ReviewOf(week.Days[1].Blocks, goal));
    }

    // a strength too
    [Fact]
    public async Task WithoutAPast_ATopicComesFirst()
    {
        var goal = world.AddGoal("Bio");
        var known = world.AddTopic(goal, 30);
        var unknown = world.AddTopic(goal, 90, TopicState.Secure);
        world.Pasts[known] = new(DateOnly.FromDateTime(Start).AddDays(-300), null);

        Assert.Equal(unknown, ReviewOf(await TodayAsync(), goal));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StartedOrDone_TodaysReviewStays_AndTomorrowGoesOn(bool done)
    {
        var goal = world.AddGoal("Bio");
        var first = world.AddTopic(goal, 30);
        var second = world.AddTopic(goal, 60);
        var review = (await TodayAsync()).Single(block => block.Block.Kind == BlockKind.Review);
        Assert.Equal(first, review.Block.TopicId);
        if (done)
        {
            world.Finish(review);
        }
        else
        {
            world.Started.Add(new StartedBlock(review.Id, goal, review.Block) { Running = true });
        }

        world.Standings![first] = new(95, TopicState.Secure);
        var week = await world.Plans().WeekAsync(TestContext.Current.CancellationToken);

        Assert.Equal(review with { Done = done }, week.Days[0].Blocks.Single(block => block.Block.Kind == BlockKind.Review));
        Assert.Equal(second, ReviewOf(week.Days[1].Blocks, goal));
    }

    // seen before the review was started, LearningEngine already counts the topic as introduced
    [Fact]
    public async Task IntroducingATopicToday_KeepsTheReviewOfToday()
    {
        var goal = world.AddGoal("Bio");
        var known = world.AddTopic(goal, 60);
        world.Pasts[known] = new(DateOnly.FromDateTime(Start).AddDays(-1), null);
        var added = world.AddTopic(goal, 50, TopicState.New);
        Assert.Equal(known, ReviewOf(await TodayAsync(), goal));

        world.Standings![added] = new(55, TopicState.Building);
        world.Pasts[added] = new(null, DateOnly.FromDateTime(Start));
        var week = await world.Plans().WeekAsync(TestContext.Current.CancellationToken);

        Assert.Equal(known, ReviewOf(week.Days[0].Blocks, goal));
        Assert.Equal(added, ReviewOf(week.Days[1].Blocks, goal));
    }

    // as long as the standings stay the same
    [Fact]
    public async Task ThePreviewComesTrue()
    {
        var goal = world.AddGoal("Bio");
        world.AddTopic(goal, 30, TopicState.Weakness);
        world.AddTopic(goal, 60);
        world.AddTopic(goal, 90, TopicState.Secure);
        world.AddTopic(goal, 40);
        await RunAsync(goal, 5);
        var preview = (await world.Plans().WeekAsync(TestContext.Current.CancellationToken)).Days.Select(day => ReviewOf(day.Blocks, goal)).ToList();

        Assert.Equal(preview, await RunAsync(goal, StudyPlanner.RollingDays));
    }

    // introduce: how many topics get their first learn session that day
    private async Task<List<Guid>> RunAsync(Guid goal, int days, HashSet<int>? missed = null, Func<int, int>? introduce = null)
    {
        var reviews = new List<Guid>();
        for (var day = 0; day < days; day++)
        {
            if (missed?.Contains(day) != true)
            {
                var blocks = await TodayAsync();
                foreach (var block in blocks)
                {
                    world.Finish(block);
                }

                reviews.Add(ReviewOf(blocks, goal));
            }

            for (var i = 0; i < (introduce?.Invoke(day) ?? 0); i++)
            {
                world.Pasts[world.AddTopic(goal, 55)] = new(null, DateOnly.FromDateTime(world.Now));
            }

            world.Now = world.Now.AddDays(1);
        }

        return reviews;
    }

    private async Task<IReadOnlyList<DayBlock>> TodayAsync() => (await world.Plans().TodayAsync(TestContext.Current.CancellationToken)).Blocks;

    private static Guid ReviewOf(IEnumerable<DayBlock> blocks, Guid goal) =>
        blocks.Single(block => block.LearningGoalId == goal && block.Block.Kind == BlockKind.Review).Block.TopicId;

    private static int Count(IEnumerable<Guid> reviews, Guid topic) => reviews.Count(entry => entry == topic);

    private static HashSet<int> Missed(string days) => [.. days.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse)];
}