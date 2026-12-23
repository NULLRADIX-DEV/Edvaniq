using Edvaniq.Services.LearningEngine.Domain;

namespace Edvaniq.Services.LearningEngine.UnitTests;

// #547: the user's own rating sets where the mastery of a topic starts
public sealed class StartValueTests
{
    private const string Alice = "alice";

    private static readonly Guid Topic = Guid.NewGuid();

    private static readonly DateTime Now = new(2026, 12, 23, 9, 0, 0, DateTimeKind.Utc);

    public static TheoryData<int> Ratings => [1, 2, 3, 4, 5];

    // Start, after one easy right, one hard right, one middle wrong, and middle right ones to secure
    [Theory]
    [InlineData(1, 42, 51, 62, 32, 4)]
    [InlineData(2, 46, 54, 65, 35, 4)]
    [InlineData(3, 50, 58, 68, 38, 4)]
    [InlineData(4, 59, 65, 73, 44, 3)]
    [InlineData(5, 68, 73, 79, 51, 2)]
    public void Rating_SetsTheStart_AndTheRuleGoesOnFromThere(
        int rating, int start, int easyRight, int hardRight, int middleWrong, int rightAnswersToSecure)
    {
        Assert.Equal(start, After(rating));
        Assert.Equal(easyRight, After(rating, (true, 1)));
        Assert.Equal(hardRight, After(rating, (true, 3)));
        Assert.Equal(middleWrong, After(rating, (false, 2)));

        var needed = Enumerable.Range(1, 10).First(count => After(rating, RightAnswers(count)) >= TopicStates.SecureFrom);
        Assert.Equal(rightAnswersToSecure, needed);
    }

    [Fact]
    public void WithoutARating_OrWithTheMiddleOne_TheDefaultApplies()
    {
        Assert.Equal(Mastery.Start, StartValue.Of(null));
        Assert.Equal(Mastery.Start, StartValue.Of(Assessment(3)));
    }

    [Theory]
    [MemberData(nameof(Ratings))]
    public void OneRightAnswer_NeverLeavesAWeakness_NorMakesATopicSecure(int rating)
    {
        foreach (var difficulty in new[] { 1, 2, 3 })
        {
            Assert.Equal(TopicState.Building, Standing(rating, (true, difficulty)).State);
        }
    }

    // 26 points apart at first, a quarter of what is left goes with every middle answer
    [Fact]
    public void TheRating_LosesItsWeight_WithEveryAnswer()
    {
        Assert.Equal(26, Apart(0), 9);
        Assert.Equal(8.2, Apart(4), 1);
        Assert.Equal(2.6, Apart(8), 1);

        static double Apart(int answers) =>
            Mastery.Of(Records(RightAnswers(answers)), Now, StartValue.Of(5)) - Mastery.Of(Records(RightAnswers(answers)), Now, StartValue.Of(1));
    }

    [Theory]
    [MemberData(nameof(Ratings))]
    public void TheRating_IntroducesNoTopic(int rating)
    {
        var standing = TopicStates.Assess([], null, Now, StartValue.Of(rating));

        Assert.Equal(TopicState.New, standing.State);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(6)]
    [InlineData(-1)]
    public void AnyOtherRating_IsRejected(int rating)
    {
        Assert.False(SelfAssessment.IsRating(rating));
        Assert.Throws<ArgumentOutOfRangeException>(() => Assessment(rating));
        Assert.Throws<ArgumentOutOfRangeException>(() => Assessment(3).Change(rating, Now));
        Assert.Throws<ArgumentOutOfRangeException>(() => StartValue.Of(rating));
    }

    [Fact]
    public void TheSameRatingAgain_ChangesNothing()
    {
        var assessment = Assessment(2);

        assessment.Change(2, Now.AddDays(1));
        Assert.Equal((2, Now), (assessment.Rating, assessment.AssessedAt));

        assessment.Change(4, Now.AddDays(1));
        Assert.Equal((4, Now.AddDays(1)), (assessment.Rating, assessment.AssessedAt));
    }

    [Theory]
    [MemberData(nameof(Ratings))]
    public void ExpiredAnswers_StillStartFromTheRating(int rating)
    {
        var records = Records((true, 2), (false, 1), (true, 3), (true, 2));
        var start = StartValue.Of(rating);
        for (var split = 1; split <= records.Count; split++)
        {
            var carry = MasteryCarry.Fold(null, Alice, Topic, records[..split], null, start: start);

            Assert.Equal(
                TopicStates.Assess(records, null, Now, start),
                TopicStates.Assess(records[split..], null, Now, start, carry));
        }
    }

    [Fact]
    public void ThePastStanding_StartsFromTheRatingToo()
    {
        var records = Records((true, 2));
        var before = MasteryChange.At(records, null, Now.AddHours(-1), start: StartValue.Of(5));
        var after = MasteryChange.At(records, null, Now, start: StartValue.Of(5));

        Assert.Equal(new TopicStanding(68, TopicState.New), before);
        Assert.Equal(new TopicStanding(76, TopicState.Building), after);
    }

    // Nothing answered wrong yet, the reason must not say so
    [Fact]
    public void IntroducedWithoutAnswers_IsAWeaknessOnlyByItsMastery()
    {
        var introduction = TopicIntroduction.Create(Alice, Topic, Guid.NewGuid(), Now);
        var standing = TopicStates.Assess([], introduction, Now, StartValue.Of(1));

        var lists = WeakAndSecure.Of([(Topic, standing)]);

        Assert.Equal(new WeakTopic(Topic, 42, WeaknessReason.Mastery), Assert.Single(lists.Weaknesses));
        Assert.Equal(TopicState.Building, TopicStates.Assess([], introduction, Now).State);
    }

    private static SelfAssessment Assessment(int rating) => SelfAssessment.Create(Alice, Topic, rating, Now);

    private static int After(int rating, params (bool Correct, int Difficulty)[] answers) => Standing(rating, answers).Mastery;

    private static TopicStanding Standing(int rating, params (bool Correct, int Difficulty)[] answers) =>
        TopicStates.Assess(Records(answers), null, Now, StartValue.Of(rating));

    private static (bool Correct, int Difficulty)[] RightAnswers(int count) => [.. Enumerable.Repeat((true, 2), count)];

    // All at the same time, so nothing decays
    private static List<LearningRecord> Records(params (bool Correct, int Difficulty)[] answers) =>
    [
        .. answers.Select((answer, index) => LearningRecord.Create(
            new Guid(index + 1, 0, 0, new byte[8]), Alice, Topic, Guid.NewGuid(), null, answer.Correct, answer.Difficulty, 3000, null, Mode.Practice, Now)),
    ];
}