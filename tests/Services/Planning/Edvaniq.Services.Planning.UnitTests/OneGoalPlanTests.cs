using Edvaniq.Services.Planning.Application;
using Edvaniq.Services.Planning.Domain;

namespace Edvaniq.Services.Planning.UnitTests;

// fixed values, today and tomorrow by the priority rule and the later days by share
public class OneGoalPlanTests
{
    private static readonly DateTime Now = new(2026, 11, 16, 10, 0, 0, DateTimeKind.Utc);
    private static readonly DateOnly Monday = new(2026, 11, 16);

    [Theory]
    [InlineData("mixed", """
        Mon R2:5/d876de L2:15/a9b506 L3:15/3abdae L1:10/81e7b3
        Tue R1:5 L2:15 L3:10
        Wed R5:5 L2:5
        Thu R3:10 L3:15 L1:5 L2:15 L2:15
        Fri R2:7 L2:15 L3:5
        Sat R1:10 L2:15 L2:15 L3:15 L2:15 L2:15 L2:5
        Sun R3:3
        short
        notReady 4
        next d876de
        """)]
    [InlineData("allNew", """
        Mon L5:15/ce33bf L4:15/1e75f7 L3:15/3abdae
        Tue R3:5 L2:15 L1:10
        Wed R5:5 L2:5
        Thu R4:10 L3:15 L5:15 L4:15 L1:5
        Fri R2:7 L2:15 L2:5
        Sat R3:10 L1:10 L2:15 L3:15 L2:15 L3:10 L2:15
        Sun R1:3
        short
        notReady
        next ce33bf
        """)]
    [InlineData("short", """
        Mon R2:5/d876de L22:5/327056 L1:10/81e7b3 L2:15/a9b506 L3:10/3abdae
        Tue R7:5 L22:5 L2:15 L3:5
        Wed R3:5 L2:5
        Thu R12:10 L7:15 L3:10 L12:15 L8:10
        Fri R8:7 L17:15 L13:5
        Sat R17:10 L4:10 L5:10 L6:10 L9:10 L10:10 L8:10 L13:5 L7:10 L12:5
        Sun R13:3
        short 11,14,15,16,18,19,20,21,23,24
        notReady
        next d876de
        """)]
    [InlineData("masteryDown", """
        Mon L5:15/ce33bf L4:15/1e75f7 L3:15/3abdae
        Tue R3:5 L2:15 L1:10
        Wed R5:5 L2:5
        Thu R4:10 L3:15 L5:15 L4:15 L1:5
        Fri R2:7 L2:15 L2:5
        Sat R3:10 L1:10 L2:15 L3:15 L2:15 L3:10 L2:15
        Sun R1:3
        short
        notReady
        next ce33bf
        """)]
    [InlineData("poolsDown", """
        Mon R2:5/d876de L2:15/a9b506 L4:15/1e75f7 L3:10/3abdae
        Tue R1:5 L2:15 L4:10
        Wed R5:5 L2:5
        Thu R4:10 L4:15 L3:15 L1:10 L2:10
        Fri R2:7 L2:15 L2:5
        Sat R3:10 L2:15 L3:15 L2:15 L4:10 L2:15 L3:5 L2:5
        Sun R1:3
        short
        notReady
        next d876de
        """)]
    [InlineData("oneDone", """
        Mon xL2:15/a9b506 R2:5/d876de L4:15/1e75f7 L3:10/3abdae
        Tue R1:5 L2:15 L4:10
        Wed R5:5 L2:5
        Thu R4:10 L4:15 L3:15 L1:10 L2:10
        Fri R2:7 L2:15 L2:5
        Sat R3:10 L2:15 L3:15 L2:15 L2:15 L4:5 L3:5 L2:10
        Sun R1:3
        short
        notReady
        next d876de
        """)]
    public async Task OneGoalWithoutExam_KeepsItsWeek(string scenario, string expected)
    {
        var week = await World(scenario).Plans().WeekAsync(TestContext.Current.CancellationToken);

        Assert.Equal(expected.ReplaceLineEndings("\n"), Text(week));
        Assert.All(week.Days.SelectMany(day => day.Blocks), block => Assert.Equal(LearningGoal.DefaultIdFor("alice"), block.LearningGoalId));
    }

    private static string Text(WeekPlanResult week)
    {
        var lines = week.Days.Select((day, index) => $"{day.StudyDay.DayOfWeek.ToString()[..3]} " + string.Join(" ", day.Blocks.Select(block =>
            $"{(block.Done ? "x" : "")}{(block.Block.Kind == BlockKind.Review ? "R" : "L")}{Number(block.Block.TopicId)}:{block.Block.Minutes}"
            + (index == 0 ? $"/{block.Id.ToString("N")[..6]}" : ""))));
        return string.Join("\n", [.. lines, $"short {Numbers(week.Plan.Shortened)}", $"notReady {Numbers(week.Plan.NotReady)}", $"next {week.Today.NextBlockId?.ToString("N")[..6]}"]).Replace(" \n", "\n", StringComparison.Ordinal);
    }

    private static int Number(Guid topic) => topic.ToByteArray()[15];

    private static string Numbers(IEnumerable<Guid> topics) => string.Join(",", topics.Select(Number));

    private static Guid Topic(int number) => new($"00000000-0000-0000-0000-0000000000{number:x2}");

    private static PlanWorld World(string scenario)
    {
        var goal = PlanWorld.DefaultGoal;
        var count = scenario == "short" ? 24 : 5;
        var world = new PlanWorld
        {
            Now = Now,
            Default = DailyBudget.Of(new Dictionary<DayOfWeek, int>
            {
                [DayOfWeek.Monday] = 45,
                [DayOfWeek.Tuesday] = 30,
                [DayOfWeek.Wednesday] = 10,
                [DayOfWeek.Thursday] = 60,
                [DayOfWeek.Friday] = 27,
                [DayOfWeek.Saturday] = 90,
                [DayOfWeek.Sunday] = 3,
            }),
            Standings = scenario switch
            {
                "masteryDown" => null,
                "allNew" => [],
                "short" => Enumerable.Range(1, count).ToDictionary(Topic, n => new TopicStanding(n * 4, n == 22 ? TopicState.Weakness : TopicState.Building)),
                _ => new()
                {
                    [Topic(1)] = new(80, TopicState.Building),
                    [Topic(2)] = new(20, TopicState.Weakness),
                    [Topic(3)] = new(50, TopicState.New),
                    [Topic(5)] = new(100, TopicState.Secure),
                },
            },
            Ready = scenario == "poolsDown" ? null : [.. Enumerable.Range(1, count).Where(n => scenario != "mixed" || n != 4).Select(Topic)],
        };
        world.Topics.AddRange(Enumerable.Range(1, count).Select(
            n => KnownTopic.Create("alice", Topic(n), goal, false, n == 3, 20 - n, new[] { 1, 3, 2, 1, 1 }[(n - 1) % 5])));
        if (scenario == "oneDone")
        {
            world.Done.Add(DoneBlock.Create(
                DayBlocks.IdFor("alice", goal, Monday, Topic(2), BlockKind.Learn, 0), "alice", goal, Monday, new Block(Topic(2), 15), Now));
        }

        return world;
    }
}