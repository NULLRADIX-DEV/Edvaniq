using Edvaniq.Services.Planning.Domain;

namespace Edvaniq.Services.Planning.UnitTests;

// #464: strengths are reviewed less often, but stay in the plan
public class StrengthTests
{
    private static readonly DateTime Now = new(2026, 11, 16, 10, 0, 0, DateTimeKind.Utc);
    private static readonly DateOnly Today = new(2026, 11, 16);

    // the example of docs/architecture.md, from LearningEngine's states to the week
    [Theory]
    [InlineData(TopicState.Secure, "1 2 3 1 2 1 2")]
    [InlineData(TopicState.Building, "1 2 3 1 2 3 1")]
    public void Strength_SitsOutEverySecondRound(TopicState state, string expected)
    {
        var standings = new Dictionary<Guid, TopicStanding>
        {
            [Id(1)] = new(30, TopicState.Weakness),
            [Id(2)] = new(60, TopicState.Building),
            [Id(3)] = new(90, state),
        };

        var week = TodayPlanner.Week([.. standings.Keys], standings, DailyBudget.Uniform(30), Now);

        Assert.Equal(expected, string.Join(" ", week.Days.Select(day => Number(day.Blocks.Single(block => block.Kind == BlockKind.Review).TopicId))));
    }

    // same size, same mastery, only the state differs
    [Theory]
    [InlineData(null, 30)]
    [InlineData(null, 60)]
    [InlineData(5, 30)]
    [InlineData(10, 30)]
    [InlineData(30, 45)]
    public void Strength_GetsLessReviewTime_AndTheSameLearnTime(int? daysToExam, int minutes)
    {
        List<TopicToPlan> topics = [new(Id(1), 1, 80), new(Id(2), 1, 80) { IsSecure = true }, new(Id(3), 1, 80)];

        var plan = Plan(topics, minutes, daysToExam);
        var without = Plan(topics, minutes, daysToExam, strengths: false);

        var strong = Minutes(plan, Id(2), BlockKind.Review);
        Assert.InRange(strong, 1, Math.Min(Minutes(plan, Id(1), BlockKind.Review), Minutes(plan, Id(3), BlockKind.Review)) - 1);
        Assert.All(topics, topic => Assert.Equal(Minutes(without, topic.TopicId, BlockKind.Learn), Minutes(plan, topic.TopicId, BlockKind.Learn)));
    }

    // a week has room for the first review of seven topics
    [Fact]
    public void Strength_StaysInEveryWeek()
    {
        for (var run = 0; run < 1000; run++)
        {
            var random = new Random(464 + run);
            var topics = RandomTopics(random, random.Next(1, 7), withNew: false);

            Assert.True(Minutes(Plan(topics, 5 * random.Next(2, 19), daysToExam: null), Id(1), BlockKind.Review) > 0, $"run {run}: no review");
        }
    }

    [Fact]
    public void Strength_IsNotLostInTheFinalPhase()
    {
        for (var run = 0; run < 1000; run++)
        {
            var random = new Random(4640 + run);
            var topics = RandomTopics(random, random.Next(0, 8));
            var (days, minutes) = (random.Next(1, 40), 5 * random.Next(2, 19));
            var finalPhase = StudyPlanner.FinalPhaseDays(days);

            Assert.True(
                InTheLast(Math.Max(finalPhase, topics.Count), Plan(topics, minutes, days)) || !InTheLast(finalPhase, Plan(topics, minutes, days, strengths: false)),
                $"run {run}: gone before the exam");

            // one round of all topics counts too, its turn may come right before a short final phase
            static bool InTheLast(int last, StudyPlan plan) => plan.Days.TakeLast(last).Any(day => day.Blocks.Any(block => block.TopicId == Id(1)));
        }
    }

    // #1319: small new topics keep their step
    [Fact]
    public void Strength_ChangesNoLearnBlock()
    {
        for (var run = 0; run < 1000; run++)
        {
            var random = new Random(46400 + run);
            var topics = RandomTopics(random, random.Next(1, 12));
            if (topics.Skip(1).All(topic => topic.IsNew))
            {
                // at 100 % it would bring the day its first review
                topics[0] = topics[0] with { Mastery = Math.Min(topics[0].Mastery, 99) };
            }

            int? days = random.Next(3) == 0 ? null : random.Next(1, 40);
            var minutes = random.Next(1, 90);

            Assert.True(
                Learn(Plan(topics, minutes, days)).SequenceEqual(Learn(Plan(topics, minutes, days, strengths: false))), $"run {run}: other learn blocks");
        }

        static IEnumerable<(DateOnly, Block)> Learn(StudyPlan plan) =>
            plan.Days.SelectMany(day => day.Blocks.Where(block => block.Kind == BlockKind.Learn).Select(block => (day.StudyDay, block)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(10)]
    public void FullMastery_KeepsTheReviews_WithoutLearnTime(int? daysToExam)
    {
        List<TopicToPlan> topics = [new(Id(1), 1, 100) { IsSecure = true }, new(Id(2), 1, 30, IsWeakness: true), new(Id(3), 1, 60)];

        var plan = Plan(topics, 30, daysToExam);

        Assert.Equal(0, Minutes(plan, Id(1), BlockKind.Learn));
        Assert.InRange(Minutes(plan, Id(1), BlockKind.Review), 1, Minutes(plan, Id(3), BlockKind.Review));
        Assert.Empty(plan.Shortened);
    }

    // the only introduced topic is done, the new one still has to come before the exam
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(10)]
    public void FullMastery_LeavesTheLearnTimeToANewTopic(int daysToExam)
    {
        List<TopicToPlan> topics = [new(Id(1), 1, 100) { IsSecure = true }, new(Id(2), 1, 50, IsNew: true)];

        var plan = Plan(topics, 30, daysToExam);

        Assert.Equal(daysToExam, plan.Days.Count);
        Assert.All(plan.Days, day => Assert.Equal(30, day.Blocks.Sum(block => block.Minutes)));
        Assert.Equal(25 * daysToExam, Minutes(plan, Id(2), BlockKind.Learn));
    }

    [Fact]
    public void FullMastery_BesideNewTopics_LeavesNoDayShort()
    {
        for (var run = 0; run < 1000; run++)
        {
            var random = new Random(4641 + run);
            List<TopicToPlan> topics =
            [
                new(Id(1), 1, 100) { IsSecure = true },
                .. Enumerable.Range(2, random.Next(1, 6)).Select(i => new TopicToPlan(Id(i), random.Next(1, 6), random.Next(100), IsNew: true, Rank: i)),
            ];
            var minutes = Enumerable.Range(0, random.Next(1, 20)).Select(_ => random.Next(4) == 0 ? random.Next(1, 6) : random.Next(1, 90)).ToList();

            var plan = StudyPlanner.Plan(topics, day => minutes[day.DayNumber - Today.DayNumber], Today, Today.AddDays(minutes.Count));

            Assert.True(minutes.SequenceEqual(plan.Days.Select(day => day.Blocks.Sum(block => block.Minutes))), $"run {run}: a day is short");
        }
    }

    [Fact]
    public void FullMasteryEverywhere_LeavesThePlanEmpty()
    {
        var standings = new Dictionary<Guid, TopicStanding> { [Id(1)] = new(100, TopicState.Secure), [Id(2)] = new(100, TopicState.Secure) };

        var week = TodayPlanner.Week([.. standings.Keys], standings, DailyBudget.Uniform(30), Now);

        Assert.All(week.Days, day => Assert.Empty(day.Blocks));
        Assert.Equal(TodayPlanEmpty.AllMastered, week.Empty);
    }

    [Fact]
    public void OnlyStrengths_TakeTurnsAsBefore()
    {
        List<TopicToPlan> topics = [.. Enumerable.Range(1, 3).Select(i => new TopicToPlan(Id(i), 1, 80 + i) { IsSecure = true })];

        var plan = Plan(topics, 30, daysToExam: null);

        Assert.Equal(
            Plan(topics, 30, daysToExam: null, strengths: false).Days.SelectMany(day => day.Blocks), plan.Days.SelectMany(day => day.Blocks));
    }

    private static StudyPlan Plan(List<TopicToPlan> topics, int minutes, int? daysToExam, bool strengths = true) => StudyPlanner.Plan(
        strengths ? topics : [.. topics.Select(topic => topic with { IsSecure = false })],
        DailyBudget.Uniform(minutes),
        Today,
        daysToExam is { } days ? Today.AddDays(days) : null);

    private static int Minutes(StudyPlan plan, Guid topic, BlockKind kind) =>
        plan.Days.SelectMany(day => day.Blocks).Where(block => block.TopicId == topic && block.Kind == kind).Sum(block => block.Minutes);

    // topic 1 is the strength
    private static List<TopicToPlan> RandomTopics(Random random, int others, bool withNew = true) =>
    [
        new(Id(1), random.Next(1, 6), random.Next(4) == 0 ? 100 : random.Next(80, 100)) { IsSecure = true },
        .. Enumerable.Range(2, others).Select(i =>
        {
            var (mastery, isNew) = (random.Next(80), withNew && random.Next(4) == 0);
            return new TopicToPlan(Id(i), random.Next(1, 6), mastery, isNew, IsWeakness: !isNew && mastery < 50, Rank: i);
        }),
    ];

    private static int Number(Guid topic) => topic.ToByteArray()[15];

    private static Guid Id(int number) => new($"00000000-0000-0000-0000-{number:x12}");
}