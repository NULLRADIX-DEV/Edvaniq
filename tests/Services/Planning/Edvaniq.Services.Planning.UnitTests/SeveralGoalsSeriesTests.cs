using Edvaniq.Services.Planning.Application;
using Edvaniq.Services.Planning.Domain;

namespace Edvaniq.Services.Planning.UnitTests;

// #584: several goals day by day, until long after their exams
public class SeveralGoalsSeriesTests
{
    private const int NearExam = 5;
    private const int FarExam = 16;
    private const int Days = 28;

    private static readonly DateTime Start = new(2026, 11, 16, 10, 0, 0, DateTimeKind.Utc);

    private readonly PlanWorld world = new();

    public static MatrixTheoryData<string, int> Series { get; } = new(["near far", "near free", "far free", "near far free"], [90, 30, 20]);

    [Theory]
    [MemberData(nameof(Series))]
    public async Task EveryDayIsFull_AndEachGoalGetsTimeUntilItsExam(string goals, int minutes)
    {
        world.Default = DailyBudget.Uniform(minutes);
        var exams = AddGoals(goals, newTopics: 2);
        var spent = exams.Keys.ToDictionary(goal => goal, _ => 0);
        var firstExam = exams.Values.Min();

        for (var day = 0; day < Days; day++)
        {
            var week = await OpenDayAsync(day);

            Assert.Equal(Enumerable.Range(day, StudyPlanner.RollingDays).Select(DayOf), week.Days.Select(shown => shown.StudyDay));
            foreach (var (shown, offset) in week.Days.Select((shown, offset) => (shown, offset)))
            {
                var open = exams.Where(goal => goal.Value is null || goal.Value > day + offset).Select(goal => goal.Key).ToList();
                Assert.Equal((day, offset, open.Count > 0 ? minutes : 0), (day, offset, shown.Blocks.Sum(block => block.Block.Minutes)));
                Assert.Equal(open.Order(), shown.Blocks.Select(block => block.LearningGoalId).Distinct().Order());
            }

            foreach (var block in week.Today.Blocks.Where(_ => day < firstExam))
            {
                spent[block.LearningGoalId] += block.Block.Minutes;
            }

            EndDay(day, week.Today.Blocks);
        }

        // the goals come from the nearest exam to none
        Assert.Equal(spent.Values.OrderDescending(), exams.Keys.Select(goal => spent[goal]));
    }

    [Theory]
    [InlineData("near far free", 2, 90, "")]
    [InlineData("near far free", 14, 20, "near far")]
    [InlineData("near free", 14, 20, "near")]
    [InlineData("far free", 14, 20, "far")]
    public async Task Hint_NamesTheGoalsShortOfTime_NeverTheOneWithoutAnExam(string goals, int newTopics, int minutes, string overbooked)
    {
        world.Default = DailyBudget.Uniform(minutes);
        var exams = AddGoals(goals, newTopics);
        var expected = overbooked.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();

        for (var day = 0; day < Days; day++)
        {
            var week = await OpenDayAsync(day);

            var named = week.Today.Overbooked.Keys.Select(NameOf).ToList();
            Assert.Subset(expected.ToHashSet(), named.ToHashSet());
            Assert.All(week.Today.Overbooked.Keys, goal => Assert.True(exams[goal] > day));
            if (day == 0)
            {
                Assert.Equal(expected.Order(), named.Order());
            }

            EndDay(day, week.Today.Blocks);
        }

        if (expected.Count == 0)
        {
            Assert.DoesNotContain(world.Standings!.Values, standing => standing.State == TopicState.New);
        }
    }

    // weaknesses first, then foundations, new topics and what was started already
    [Theory]
    [InlineData(20)]
    [InlineData(30)]
    [InlineData(40)]
    public async Task Overbooked_WeaknessesAndFoundationsStayTheLongest(int minutes)
    {
        world.Default = DailyBudget.Uniform(minutes);
        var exams = AddGoals("near far", newTopics: 5);
        var weak = new HashSet<Guid>();
        foreach (var goal in exams.Keys)
        {
            weak.Add(world.AddTopic(goal, 10, TopicState.Weakness));
            AddFoundation(goal);
            for (var topic = 0; topic < 8; topic++)
            {
                world.AddTopic(goal, 65, TopicState.Building, size: 4);
            }
        }

        var orders = 0;
        for (var day = 0; day < FarExam; day++)
        {
            var week = await OpenDayAsync(day);
            var shortened = week.Today.Plan.Shortened.ToHashSet();
            var soon = week.Days.Take(2).SelectMany(shown => shown.Blocks).Select(block => block.Block.TopicId).ToHashSet();

            // with only fixed days left, every topic without a block is named
            var fixedOnly = exams.Where(goal => goal.Value <= day + 2).Select(goal => goal.Key).ToHashSet();
            Assert.DoesNotContain(world.Topics.Where(topic => !fixedOnly.Contains(topic.LearningGoalId)), topic => shortened.Contains(topic.TopicId) && PlaceOf(topic.TopicId) == 0);

            // once only fixed days and the final phase are left, new topics don't take part
            foreach (var goal in exams.Where(goal => goal.Value > day + 2 + StudyPlanner.FinalPhaseDays(goal.Value!.Value - day)).Select(goal => goal.Key))
            {
                var topics = world.Topics.Where(topic => topic.LearningGoalId == goal).Select(topic => topic.TopicId).ToList();
                var first = topics.Where(shortened.Contains).Select(PlaceOf).DefaultIfEmpty(int.MaxValue).Min();
                Assert.All(topics.Where(topic => PlaceOf(topic) > first), topic => Assert.True(shortened.Contains(topic) || soon.Contains(topic)));
                orders += first < int.MaxValue ? 1 : 0;
            }

            EndDay(day, week.Today.Blocks);
        }

        Assert.True(orders > 2, $"Only {orders} plans were shortened.");
        Assert.Subset(world.Done.Where(block => block.Kind == BlockKind.Learn).Select(block => block.TopicId).ToHashSet(), weak);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ShortenedTopics_ComeBack_WithMoreTime(bool moreMinutes)
    {
        world.Default = DailyBudget.Uniform(20);
        var goals = AddGoals("near far", newTopics: 20).Keys.ToList();
        var week = await OpenDayAsync(0);
        var before = ShortenedOfFar(week);
        EndDay(0, week.Today.Blocks);

        if (moreMinutes)
        {
            world.Default = DailyBudget.Uniform(60);
        }
        else
        {
            world.Goals.RemoveAll(goal => goal.Id == goals[0]);
            world.Topics.RemoveAll(topic => topic.LearningGoalId == goals[0]);
        }

        Assert.ProperSubset(before, ShortenedOfFar(await OpenDayAsync(1)));

        HashSet<Guid> ShortenedOfFar(WeekPlanResult plan) =>
            [.. world.Topics.Where(topic => topic.LearningGoalId == goals[1]).Select(topic => topic.TopicId).Intersect(plan.Today.Plan.Shortened)];
    }

    // the ids come from the day and the topic, so equal blocks have equal ids
    [Theory]
    [InlineData(90)]
    [InlineData(20)]
    public async Task ACompletedGoal_ChangesNothingForTheOthers(int minutes)
    {
        world.Default = DailyBudget.Uniform(minutes);
        var exams = AddGoals("near far free", newTopics: 4);
        var near = exams.Keys.First();
        for (var day = 0; day <= NearExam; day++)
        {
            EndDay(day, (await OpenDayAsync(day)).Today.Blocks);
        }

        var before = await OpenDayAsync(NearExam + 1);
        world.Complete(near);
        AssertSame(before, await OpenDayAsync(NearExam + 1));

        var (goal, topics) = (world.Goals.Single(entry => entry.Id == near), world.Topics.Where(topic => topic.LearningGoalId == near).ToList());
        Assert.Contains(topics, topic => world.Standings![topic.TopicId].Mastery < 95);
        var (with, without) = (world.Kept, world.Kept);
        for (var day = NearExam + 1; day < Days; day++)
        {
            world.Kept = with;
            var week = await OpenDayAsync(day);
            with = world.Kept;

            world.Goals.Remove(goal);
            topics.ForEach(topic => world.Topics.Remove(topic));
            world.Kept = without;
            AssertSame(await OpenDayAsync(day), week);
            without = world.Kept;
            world.Goals.Add(goal);
            world.Topics.AddRange(topics);

            EndDay(day, week.Today.Blocks);
        }
    }

    private static void AssertSame(WeekPlanResult expected, WeekPlanResult actual)
    {
        Assert.NotEmpty(expected.Today.Blocks);
        Assert.Equal(expected.Days.SelectMany(day => day.Blocks), actual.Days.SelectMany(day => day.Blocks));
    }

    // from the nearest exam to none, each with its exam as days from the start
    private Dictionary<Guid, int?> AddGoals(string names, int newTopics)
    {
        var exams = new Dictionary<Guid, int?>();
        foreach (var name in names.Split(' '))
        {
            int? exam = name switch { "near" => NearExam, "far" => FarExam, _ => null };
            var goal = world.AddGoal(name, exam is { } days ? DayOf(days) : null);
            exams.Add(goal, exam);
            world.AddTopic(goal, 20, TopicState.Weakness);
            world.AddTopic(goal, 60, TopicState.Building);
            world.AddTopic(goal, 90, TopicState.Secure);
            for (var topic = 0; topic < newTopics; topic++)
            {
                world.AddTopic(goal, 50, TopicState.New);
            }
        }

        return exams;
    }

    private Guid AddFoundation(Guid goal)
    {
        var id = world.AddTopic(goal, 65, TopicState.Building);
        world.Topics.Single(topic => topic.TopicId == id).Update(goal, hidden: false, isFoundation: true, rank: world.Topics.Count);
        return id;
    }

    private Task<WeekPlanResult> OpenDayAsync(int day)
    {
        world.Now = Start.AddDays(day);
        return world.Plans().WeekAsync(TestContext.Current.CancellationToken);
    }

    // every third topic of a day goes wrong, a topic without a block fades
    private void EndDay(int day, IReadOnlyList<DayBlock> blocks)
    {
        foreach (var block in blocks.Where(block => !block.Done))
        {
            world.Finish(block);
        }

        var learned = blocks.Select(block => block.Block.TopicId).ToHashSet();
        foreach (var (topic, place) in world.Topics.Select((topic, place) => (topic.TopicId, place)))
        {
            var standing = world.Standings![topic];
            if (standing.State == TopicState.New && !learned.Contains(topic))
            {
                continue;
            }

            var change = !learned.Contains(topic) ? -1 : (day + place) % 3 == 0 ? -8 : 10;
            var mastery = Math.Clamp(standing.Mastery + change, 0, 95);
            world.Standings![topic] = new(mastery, mastery < 50 ? TopicState.Weakness : mastery < 80 ? TopicState.Building : TopicState.Secure);
        }
    }

    private int PlaceOf(Guid topic) => world.Standings![topic].State switch
    {
        TopicState.Weakness => 0,
        _ when world.Topics.Single(entry => entry.TopicId == topic).IsFoundation => 1,
        TopicState.New => 2,
        _ => 3,
    };

    private string NameOf(Guid goal) => world.Goals.Single(entry => entry.Id == goal).Name!;

    private static DateOnly DayOf(int day) => DateOnly.FromDateTime(Start).AddDays(day);
}