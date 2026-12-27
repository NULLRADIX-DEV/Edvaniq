using Edvaniq.Services.Planning.Domain;

namespace Edvaniq.Services.Planning.UnitTests;

// #514: a new topic keeps its learn time before one already introduced
public class ShorteningTests
{
    private static readonly DateTime Start = new(2026, 11, 16, 10, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void SmallNewTopic_StaysBeforeHeavierTopicsInProgress()
    {
        var topics = Enumerable.Range(1, 4)
            .Select(number => new TopicToPlan(Id(number), 6, number == 4 ? 90 : 60) { IsSecure = number == 4 })
            .Append(new TopicToPlan(Id(5), 1, 50, IsNew: true))
            .ToList();

        // 3 x 15 learn minutes, room for three
        var plan = StudyPlanner.Plan(topics, DailyBudget.Uniform(20), Day(0), Day(3));

        Assert.Equal([Id(3), Id(4)], plan.Shortened);
        Assert.Contains(plan.Days[0].Blocks, block => block.TopicId == Id(5) && block.Kind == BlockKind.Learn);
    }

    [Fact]
    public void WeaknessesAndFoundations_StayBeforeNewTopics()
    {
        var weakness = new TopicToPlan(Id(1), 1, 40, IsWeakness: true);
        var foundation = new TopicToPlan(Id(2), 1, 70, IsFoundation: true);
        var newTopics = Enumerable.Range(3, 3).Select(number => new TopicToPlan(Id(number), 6, 50, IsNew: true));

        var plan = StudyPlanner.Plan([weakness, foundation, .. newTopics], DailyBudget.Uniform(20), Day(0), Day(3));

        Assert.Equal([Id(4), Id(5)], plan.Shortened);
    }

    [Fact]
    public async Task ShortenedForNewTopics_KeepsItsReviews_AndLearnsAgainInTheFinalPhase()
    {
        const int DaysToExam = 8;
        var world = new PlanWorld { Default = DailyBudget.Uniform(15) };
        var goal = world.AddGoal("Bio", Day(DaysToExam));
        var inProgress = world.AddTopic(goal, 60, TopicState.Building, size: 4);
        var newTopics = Enumerable.Range(0, 7).Select(_ => world.AddTopic(goal, 50, TopicState.New)).ToList();
        var (shortened, reviewed, learned) = (new List<int>(), new List<int>(), new List<int>());

        for (var day = 0; day < DaysToExam; day++)
        {
            world.Now = Start.AddDays(day);
            var today = await world.Plans().TodayAsync(TestContext.Current.CancellationToken);
            Assert.DoesNotContain(today.Plan.Shortened, topic => world.Standings![topic].State == TopicState.New);
            if (today.Plan.Shortened.Contains(inProgress))
            {
                shortened.Add(day);
            }

            foreach (var block in today.Blocks)
            {
                if (block.Block.TopicId == inProgress)
                {
                    (block.Block.Kind == BlockKind.Review ? reviewed : learned).Add(day);
                }

                world.Finish(block);
                world.Standings![block.Block.TopicId] = new(60, TopicState.Building);
            }
        }

        Assert.Equal([0, 1], shortened);
        Assert.Equal([0, 3], reviewed.Take(2));
        Assert.Contains(DaysToExam - StudyPlanner.FinalPhaseDays(DaysToExam), learned);
        Assert.All(newTopics, topic => Assert.NotEqual(TopicState.New, world.Standings![topic].State));
    }

    [Theory]
    [InlineData(1, 9)]
    [InlineData(2, 8)]
    [InlineData(3, 7)]
    public async Task TopicsWithoutTime_AreNamed_UntilTheExam(int daysToExam, int without)
    {
        var world = new PlanWorld { Default = DailyBudget.Uniform(20) };
        var goal = world.AddGoal("Bio", Day(daysToExam));
        for (var topic = 0; topic < 10; topic++)
        {
            world.AddTopic(goal, 60, TopicState.Building);
        }

        var today = await world.Plans().TodayAsync(TestContext.Current.CancellationToken);

        Assert.Equal(without, today.Plan.Shortened.Count);
        Assert.DoesNotContain(today.Blocks, block => block.Block.Kind == BlockKind.Learn && today.Plan.Shortened.Contains(block.Block.TopicId));
    }

    // a mastered topic is nothing to repeat, the new ones still get their time
    [Fact]
    public async Task NewTopicsBesideAMasteredOne_AreNamed_AndTheBudgetIsTheCause()
    {
        var world = new PlanWorld { Default = DailyBudget.Uniform(20) };
        var goal = world.AddGoal("Bio", Day(2));
        world.AddTopic(goal, 100, TopicState.Secure);
        for (var topic = 0; topic < 5; topic++)
        {
            world.AddTopic(goal, 50, TopicState.New);
        }

        var today = await world.Plans().TodayAsync(TestContext.Current.CancellationToken);

        Assert.NotEmpty(today.Plan.Shortened);
        Assert.Equal(OverbookedCause.Budget, today.Overbooked[goal].Cause);
    }

    private static Guid Id(int number) => new($"00000000-0000-0000-0000-{number:x12}");

    private static DateOnly Day(int offset) => DateOnly.FromDateTime(Start).AddDays(offset);
}