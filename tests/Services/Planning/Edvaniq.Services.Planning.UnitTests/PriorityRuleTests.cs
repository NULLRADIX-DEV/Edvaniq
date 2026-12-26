using Edvaniq.Services.Planning.Domain;

namespace Edvaniq.Services.Planning.UnitTests;

public class PriorityRuleTests
{
    private const int Never = int.MaxValue;

    private static readonly DateOnly Today = new(2026, 12, 23);

    private static readonly Guid Weak = Id(11);

    private static readonly Guid Fresh = Id(12);

    private static readonly Guid Building = Id(13);

    private static readonly Guid Secure = Id(14);

    private static readonly Dictionary<Guid, TopicStanding> Standings = new()
    {
        [Weak] = new(30, TopicState.Weakness),
        [Fresh] = new(50, TopicState.New),
        [Building] = new(60, TopicState.Building),
        [Secure] = new(90, TopicState.Secure),
    };

    // A91, the candidates come in the wrong order on purpose
    [Theory]
    [InlineData(35, "review 5, weak 15, new 15")]
    [InlineData(20, "review 5, weak 15")]
    public void DueComesBeforeWeaknessBeforeNew_UntilTheBudgetIsFull(int budget, string expected)
    {
        var picked = Pick(budget, Goal(1, 10, budget, Learn(Fresh), Learn(Weak), Review(Weak)));

        Assert.Equal(expected, Text(picked));
    }

    [Fact]
    public void TheRest_FillsWhatIsLeft_WeakestFirst()
    {
        var picked = Pick(65, Goal(1, 10, 65, Learn(Secure), Learn(Building), Learn(Fresh), Learn(Weak), Review(Building)));

        Assert.Equal("review 5, weak 15, new 15, building 15, secure 15", Text(picked));
    }

    [Theory]
    [InlineData(3, 21)]
    [InlineData(1, 2)]
    [InlineData(150, 151)]
    [InlineData(4000, Never)]
    public void SameMastery_TheNearerExamComesFirst(int nearer, int further)
    {
        var (first, second) = (Id(21), Id(22));
        var standings = Weaknesses((first, 40), (second, 40));

        // the further exam has the smaller id on purpose
        var picked = PriorityRule.Pick([Goal(1, further, 15, Learn(second)), Goal(2, nearer, 15, Learn(first))], standings, 30, Today);

        Assert.Equal([first, second], Topics(picked));
    }

    // same mastery and same exam: the goal's id, then the place in the material
    [Theory]
    [InlineData(TopicState.Weakness)]
    [InlineData(TopicState.New)]
    [InlineData(TopicState.Building)]
    public void FullTie_GoesByGoalThenByMaterial(TopicState state)
    {
        var (first, second, third, fourth) = (Id(24), Id(23), Id(22), Id(21));
        var standings = new[] { first, second, third, fourth }.ToDictionary(topic => topic, _ => new TopicStanding(40, state));
        var goals = new[] { Goal(2, 10, 30, Learn(third), Learn(fourth)), Goal(1, 10, 30, Learn(first), Learn(second)) };

        Assert.Equal([first, second, third, fourth], Topics(PriorityRule.Pick(goals, standings, 60, Today)));
        Assert.Equal([first, second, third], Topics(PriorityRule.Pick([.. goals.Reverse()], standings, 45, Today)));
    }

    // 130 minutes for a day of 40, each goal could fill it alone
    [Fact]
    public void OverbookedDay_KeepsTheFrontOfTheOrder()
    {
        var picked = Pick(
            40,
            Goal(1, 5, 65, Learn(Building), Learn(Secure), Learn(Fresh), Learn(Weak), Review(Weak)),
            Goal(2, 9, 65, Learn(Secure), Learn(Building), Learn(Fresh), Learn(Weak), Review(Building)));

        Assert.Equal([new(Id(1), Review(Weak)), new(Id(2), Review(Building)), new(Id(1), Learn(Weak)), new(Id(2), Learn(Weak))], picked);
    }

    // the examples of docs/architecture.md
    [Fact]
    public void Weaknesses_GoByMasteryAndExamTogether()
    {
        var standings = Weaknesses((Id(21), 40), (Id(22), 40), (Id(23), 20), (Id(24), 40), (Id(25), 45));
        GoalCandidates[] goals =
        [
            Goal(1, Never, 15, Learn(Id(21))),
            Goal(2, 21, 15, Learn(Id(22))),
            Goal(3, Never, 15, Learn(Id(23))),
            Goal(4, 7, 15, Learn(Id(24))),
            Goal(5, 1, 15, Learn(Id(25))),
        ];

        var picked = PriorityRule.Pick(goals, standings, 75, Today);

        Assert.Equal([Id(25), Id(24), Id(23), Id(22), Id(21)], Topics(picked));
    }

    // weak only by its last answers, LearningEngine's state decides and not the mastery
    [Fact]
    public void WeaknessWithAHighMastery_StillComesBeforeNewAndRest()
    {
        var standings = new Dictionary<Guid, TopicStanding>(Standings) { [Weak] = new(70, TopicState.Weakness) };

        var picked = PriorityRule.Pick([Goal(1, 10, 45, Learn(Building), Learn(Fresh), Learn(Weak))], standings, 45, Today);

        Assert.Equal([Weak, Fresh, Building], Topics(picked));
    }

    [Fact]
    public void UnknownState_BelongsToTheRest()
    {
        var standings = new Dictionary<Guid, TopicStanding>(Standings) { [Id(21)] = new(10, null) };

        var picked = PriorityRule.Pick([Goal(1, 10, 45, Learn(Id(21)), Learn(Fresh), Learn(Weak))], standings, 45, Today);

        Assert.Equal([Weak, Fresh, Id(21)], Topics(picked));
    }

    [Fact]
    public void WithoutLearningEngine_ReviewsComeFirst_ThenTheMaterialInOrder()
    {
        var picked = PriorityRule.Pick(
            [Goal(1, 10, 50, Learn(Secure), Learn(Weak), Learn(Building), Review(Weak))], new Dictionary<Guid, TopicStanding>(), 50, Today);

        Assert.Equal("review 5, secure 15, weak 15, building 15", Text(picked));
    }

    [Fact]
    public void NewTopics_KeepTheOrderOfTheMaterial_WhateverIsReviewed()
    {
        var (first, second) = (Id(22), Id(21));

        var picked = Pick(35, Goal(1, 10, 35, Review(second), Learn(first), Learn(second)));

        Assert.Equal([second, first, second], Topics(picked));
    }

    [Fact]
    public void TwoLearnBlocksOfATopic_BothStay_OneAfterTheOther()
    {
        var (first, second) = (Id(21), Id(22));
        var standings = Weaknesses((first, 40), (second, 40));
        var goal = Goal(1, 10, 40, Learn(first), Learn(second), Learn(first, 10));

        var weak = PriorityRule.Pick([goal], standings, 40, Today);
        var fresh = PriorityRule.Pick([goal], new Dictionary<Guid, TopicStanding>(), 40, Today);

        PickedBlock[] expected = [new(Id(1), Learn(first)), new(Id(1), Learn(first, 10)), new(Id(1), Learn(second))];
        Assert.Equal(expected, weak);
        Assert.Equal(expected, fresh);
    }

    [Theory]
    [InlineData(29, "weak 15, new 14")]
    [InlineData(20, "weak 15, new 5")]
    [InlineData(19, "weak 15")]
    [InlineData(5, "weak 5")]
    public void LearnBlock_GetsShorter_ButNeverBelowFiveMinutes(int budget, string expected) =>
        Assert.Equal(expected, Text(Pick(budget, Goal(1, 10, budget, Learn(Weak), Learn(Fresh)))));

    [Fact]
    public void Review_IsLeftOutRatherThanCut()
    {
        var picked = Pick(8, Goal(1, 10, 8, Review(Weak, 10), Learn(Weak)));

        Assert.Equal("weak 8", Text(picked));
    }

    [Fact]
    public void FullShare_StopsOnlyItsOwnGoal()
    {
        var standings = Weaknesses((Id(21), 10), (Id(22), 10), (Id(23), 40));

        var picked = PriorityRule.Pick(
            [Goal(1, 3, 20, Learn(Id(21)), Learn(Id(22))), Goal(2, 30, 15, Learn(Id(23)))], standings, 60, Today);

        Assert.Equal([new(Id(1), Learn(Id(21))), new(Id(1), Learn(Id(22), 5)), new(Id(2), Learn(Id(23)))], picked);
    }

    [Fact]
    public void ReviewsOfAllGoals_ComeBeforeTheFirstWeakness()
    {
        var picked = Pick(40, Goal(1, 30, 20, Review(Building), Learn(Building)), Goal(2, 3, 20, Learn(Weak), Review(Weak)));

        Assert.Equal([new(Id(2), Review(Weak)), new(Id(1), Review(Building)), new(Id(2), Learn(Weak)), new(Id(1), Learn(Building))], picked);
    }

    [Theory]
    [InlineData(-1, false)]
    [InlineData(0, false)]
    [InlineData(1, true)]
    public void GoalIsLeftOut_FromItsExamDayOn(int daysToExam, bool planned)
    {
        var picked = Pick(60, Goal(1, daysToExam, 20, Review(Weak), Learn(Weak)), Goal(2, Never, 40, Learn(Building)));

        Assert.Equal(planned ? [Weak, Weak, Building] : [Building], Topics(picked));
    }

    [Theory]
    [InlineData(-5)]
    [InlineData(0)]
    [InlineData(4)]
    public void BudgetBelowFiveMinutes_GivesNothing(int budget) =>
        Assert.Empty(Pick(budget, Goal(1, 10, 60, Review(Weak, 3), Learn(Weak))));

    [Fact]
    public void NoGoals_GiveNothing() =>
        Assert.Empty(Pick(60));

    [Fact]
    public void SameGoalTwice_Throws() =>
        Assert.Throws<ArgumentException>(() => Pick(60, Goal(1, 3, 30), Goal(1, 5, 30)));

    [Fact]
    public void GeneratedGoals_StayWithinBudgetAndShares_InAnyOrder()
    {
        var random = new Random(461);
        for (var run = 0; run < 5000; run++)
        {
            var (goals, standings) = Generate(random);
            var budget = random.Next(0, 200);

            var picked = PriorityRule.Pick(goals, standings, budget, Today);

            Assert.True(picked.Sum(entry => entry.Block.Minutes) <= budget, $"Run {run} is over the budget.");
            Assert.All(goals, goal => Assert.True(
                picked.Where(entry => entry.LearningGoalId == goal.Day.LearningGoalId).Sum(entry => entry.Block.Minutes) <= goal.Day.Minutes,
                $"Run {run} is over the share of a goal."));
            Assert.All(picked, entry => Assert.True(entry.Block.Minutes > 0));

            var shuffled = goals.ToArray();
            random.Shuffle(shuffled);
            Assert.Equal(picked, PriorityRule.Pick(shuffled, standings, budget, Today));
        }
    }

    private static (GoalCandidates[] Goals, Dictionary<Guid, TopicStanding> Standings) Generate(Random random)
    {
        var standings = new Dictionary<Guid, TopicStanding>();
        var goals = Enumerable.Range(1, random.Next(1, 6)).Select(goal =>
        {
            var blocks = new List<Block>();
            for (var i = 0; i < random.Next(0, 7); i++)
            {
                var topic = Id((goal * 100) + random.Next(5));
                standings[topic] = new(random.Next(0, 101), Enum.GetValues<TopicState>()[random.Next(4)]);
                blocks.Add(random.Next(4) == 0 ? Review(topic, random.Next(1, 15)) : Learn(topic, random.Next(1, 16)));
            }

            return Goal(goal, random.Next(4) == 0 ? Never : random.Next(-2, 40), random.Next(0, 80), [.. blocks]);
        }).ToArray();
        return (goals, standings);
    }

    private static IReadOnlyList<PickedBlock> Pick(int budget, params GoalCandidates[] goals) =>
        PriorityRule.Pick(goals, Standings, budget, Today);

    private static GoalCandidates Goal(int id, int daysToExam, int minutes, params Block[] blocks) =>
        new(new GoalDay(Id(id), blocks, minutes), daysToExam == Never ? null : Today.AddDays(daysToExam));

    private static Block Learn(Guid topicId, int minutes = 15) => new(topicId, minutes);

    private static Block Review(Guid topicId, int minutes = 5) => new(topicId, minutes, BlockKind.Review);

    private static Dictionary<Guid, TopicStanding> Weaknesses(params (Guid Topic, int Mastery)[] topics) =>
        topics.ToDictionary(topic => topic.Topic, topic => new TopicStanding(topic.Mastery, TopicState.Weakness));

    private static IEnumerable<Guid> Topics(IEnumerable<PickedBlock> picked) => picked.Select(entry => entry.Block.TopicId);

    private static string Text(IEnumerable<PickedBlock> picked) =>
        string.Join(", ", picked.Select(entry => $"{Name(entry.Block)} {entry.Block.Minutes}"));

    private static string Name(Block block) =>
        block.Kind == BlockKind.Review ? "review"
        : block.TopicId == Weak ? "weak"
        : block.TopicId == Fresh ? "new"
        : block.TopicId == Building ? "building"
        : "secure";

    private static Guid Id(int id) => new(id, 0, 0, new byte[8]);
}