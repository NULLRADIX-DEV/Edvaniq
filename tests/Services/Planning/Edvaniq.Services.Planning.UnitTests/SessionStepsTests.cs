using Edvaniq.Services.Planning.Domain;

namespace Edvaniq.Services.Planning.UnitTests;

// #377: the fixed steps of a session.
public class SessionStepsTests
{
    private static readonly SessionStep EmptyReview = new(SessionStepKind.Review, Empty: true);
    private static readonly SessionStep Unit = new(SessionStepKind.IntroductionUnit);
    private static readonly SessionStep Quiz = new(SessionStepKind.Quiz, Questions: SessionSteps.QuizQuestions);
    private static readonly Guid Goal = new("00000000-0000-0000-0000-0000000000a0");
    private static readonly Guid Topic = new("00000000-0000-0000-0000-00000000000a");
    private static readonly DateOnly Today = new(2026, 11, 12);
    private static readonly DateTime Now = new(2026, 11, 12, 10, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void NewTopic_GetsTheUnitBeforeTheQuiz() =>
        Assert.Equal(new[] { EmptyReview, Unit, Quiz }, SessionSteps.For(BlockKind.Learn, topicIsNew: true, reviewIsEmpty: true));

    [Fact]
    public void KnownTopic_GetsOnlyTheQuiz() =>
        Assert.Equal(new[] { EmptyReview, Quiz }, SessionSteps.For(BlockKind.Learn, topicIsNew: false, reviewIsEmpty: true));

    // A review block never introduces a topic, even one LearningEngine calls new.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ReviewBlock_GetsOnlyTheQuiz(bool topicIsNew) =>
        Assert.Equal(new[] { EmptyReview, Quiz }, SessionSteps.For(BlockKind.Review, topicIsNew, reviewIsEmpty: true));

    [Fact]
    public void ReviewWithContent_IsAStepToDo() =>
        Assert.Equal(new[] { new SessionStep(SessionStepKind.Review), Quiz }, SessionSteps.For(BlockKind.Review, topicIsNew: false, reviewIsEmpty: false));

    public static TheoryData<int, int, int, bool> Contents => new()
    {
        { 0, 0, 0, true },
        { 1, 0, 0, false },
        { 0, 1, 0, false },
        { 0, 0, 1, false },
    };

    [Theory]
    [MemberData(nameof(Contents))]
    public void Session_LeavesOutOnlyAReviewWithoutContent(int cards, int questions, int refresh, bool empty)
    {
        var block = DayBlocks.WithIds("alice", Goal, Today, [new Block(Topic, 15)])[0];
        var session = Session.Start(Guid.NewGuid(), "alice", Goal, Today, block, Now);
        var content = new ReviewContent(
            cards, [], [.. Enumerable.Range(0, questions).Select(_ => Guid.NewGuid())], [.. Enumerable.Range(0, refresh).Select(_ => new ReviewRefresh(Topic, 2))]);

        session.Attach(Review.Create(session.Id, "alice", 10, content, ReviewSources.None));

        Assert.Equal(empty, session.Steps[0].Empty);
    }

    [Fact]
    public void Session_KeepsTheStepsOfItsStart()
    {
        var block = DayBlocks.WithIds("alice", Goal, Today, [new Block(Topic, 15)])[0];

        Assert.Equal(new[] { EmptyReview, Unit, Quiz }, Session.Start(Guid.NewGuid(), "alice", Goal, Today, block, Now, topicIsNew: true).Steps);
        Assert.Equal(
            new[] { EmptyReview, Quiz with { Questions = 15 } }, Session.Start(Guid.NewGuid(), "alice", Goal, Today, block, Now, topicIsNew: false).Steps);
    }

    // #1267: a minute per question, never more than Assessment takes
    [Theory]
    [InlineData(1, 1)]
    [InlineData(5, 5)]
    [InlineData(12, 12)]
    [InlineData(15, 15)]
    [InlineData(20, 20)]
    [InlineData(21, 20)]
    [InlineData(600, 20)]
    public void LearnBlockOfAKnownTopic_FillsItsTimeWithQuestions(int minutes, int questions)
    {
        Assert.Equal(questions, SessionSteps.QuestionsFor(new Block(Topic, minutes), topicIsNew: false));
        Assert.True(minutes > SessionSteps.MaxQuizQuestions || questions * TimeNeeds.SecondsPerQuestion == minutes * 60);
    }

    [Theory]
    [InlineData(BlockKind.Learn, true)]
    [InlineData(BlockKind.Review, true)]
    [InlineData(BlockKind.Review, false)]
    public void NewTopicAndReview_KeepTheirFiveQuestions(BlockKind kind, bool topicIsNew) =>
        Assert.All([1, 5, 15], minutes => Assert.Equal(5, SessionSteps.QuestionsFor(new Block(Topic, minutes, kind), topicIsNew)));

    // The same rule as the planner: new when LearningEngine says so or doesn't know the topic, a state Planning doesn't
    // know is not new.
    [Theory]
    [InlineData("new", true)]
    [InlineData("building", false)]
    [InlineData("weakness", false)]
    [InlineData("secure", false)]
    [InlineData(null, false)]
    public void IsNew_FollowsLearningEngine(string? state, bool isNew)
    {
        var standings = new Dictionary<Guid, TopicStanding> { [Topic] = new(50, ParseState(state)) };

        Assert.Equal(isNew, TodayPlanner.IsNew(Topic, standings));
    }

    [Fact]
    public void IsNew_ForATopicLearningEngineDoesNotKnow() =>
        Assert.True(TodayPlanner.IsNew(Topic, new Dictionary<Guid, TopicStanding>()));

    // The integration tests start a learn block of a known topic: one with mastery 20 gets one on a day of 30 minutes.
    [Fact]
    public void KnownWeakTopic_HasALearnBlockToday()
    {
        var plan = TodayPlanner.Plan([Topic], new Dictionary<Guid, TopicStanding> { [Topic] = new(20, TopicState.Building) }, DailyBudget.Uniform(30), Now);

        Assert.Contains(plan.Blocks, block => block.Kind == BlockKind.Learn);
    }

    private static TopicState? ParseState(string? state) => state is null ? null : Enum.Parse<TopicState>(state, ignoreCase: true);
}