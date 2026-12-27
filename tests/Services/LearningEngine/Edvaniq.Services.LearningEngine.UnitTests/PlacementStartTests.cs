using Edvaniq.Services.LearningEngine.Domain;

namespace Edvaniq.Services.LearningEngine.UnitTests;

// #551: the short test corrects where the mastery of a tested topic starts
public sealed class PlacementStartTests
{
    private const string Alice = "alice";

    private static readonly Guid Topic = new("00000000-0000-0000-0000-00000000000a");

    private static readonly DateTime TestAt = new(2026, 1, 5, 8, 0, 0, DateTimeKind.Utc);

    private static readonly DateTime Now = TestAt.AddDays(30);

    // Right and wrong answers in the short test, 0 is no rating
    [Theory]
    [InlineData(0, 50, 62, 53, 45, 59, 46)]
    [InlineData(1, 42, 59, 51, 42, 55, 42)]
    [InlineData(2, 46, 61, 52, 43, 57, 44)]
    [InlineData(3, 50, 62, 53, 45, 59, 46)]
    [InlineData(4, 59, 65, 56, 48, 64, 51)]
    [InlineData(5, 68, 68, 59, 51, 68, 55)]
    public void TheShortTest_CorrectsTheStart(int rating, int none, int twoRight, int mixed, int twoWrong, int oneRight, int oneWrong)
    {
        Assert.Equal(none, StartAfter(rating));
        Assert.Equal(twoRight, StartAfter(rating, true, true));
        Assert.Equal(mixed, StartAfter(rating, true, false));
        Assert.Equal(mixed, StartAfter(rating, false, true));
        Assert.Equal(twoWrong, StartAfter(rating, false, false));
        Assert.Equal(oneRight, StartAfter(rating, true));
        Assert.Equal(oneWrong, StartAfter(rating, false));
    }

    // Three answers make quarters, 62.5 and 63.5 go up like every percent here
    [Theory]
    [InlineData(2, 3, 0, 62.5, 63)]
    [InlineData(3, 3, 0, 63.5, 64)]
    [InlineData(2, 2, 1, 56, 56)]
    [InlineData(1, 1, 2, 48.5, 49)]
    [InlineData(5, 0, 3, 48.5, 49)]
    public void ThreeAnswers_RoundLikeEveryMastery(int rating, int right, int wrong, double exact, int shown)
    {
        Assert.Equal(exact, StartValue.Corrected(StartValue.Of(rating), right, wrong));
        Assert.Equal(shown, StartAfter(rating, [.. Enumerable.Repeat(true, right), .. Enumerable.Repeat(false, wrong)]));
    }

    [Fact]
    public void AnyNumberOfAnswers_StaysOnTheScaleOfTheRatings()
    {
        for (var rating = SelfAssessment.Lowest; rating <= SelfAssessment.Highest; rating++)
        {
            var start = StartValue.Of(rating);
            for (var right = 0; right <= 20; right++)
            {
                for (var wrong = 0; wrong <= 20; wrong++)
                {
                    Assert.InRange(StartValue.Corrected(start, right, wrong), 42, 68);
                }
            }

            Assert.True(StartValue.Corrected(start, 3, 0) >= start);
            Assert.True(StartValue.Corrected(start, 0, 3) <= start);
        }
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(3, true)]
    [InlineData(5, true)]
    public void OneRightAnswerAfterTheTest_IsNeitherAWeaknessNorSecure(int rating, bool correctInTest)
    {
        foreach (var difficulty in new[] { 1, 2, 3 })
        {
            var records = Test(correctInTest, correctInTest);
            records.Add(Record(50, TestAt.AddDays(1), true, difficulty));

            Assert.Equal(TopicState.Building, TopicStates.Assess(records, null, TestAt.AddDays(1), StartValue.Of(rating)).State);
        }
    }

    // No decay, and a hard question pulls no further than an easy one
    [Fact]
    public void TheCorrectedStart_StaysTheSame_WhateverTheDifficultyAndTheTime()
    {
        foreach (var difficulty in new int?[] { null, 1, 2, 3 })
        {
            var records = new List<LearningRecord> { Record(1, TestAt, true, difficulty, Mode.Placement) };

            Assert.Equal(new TopicStanding(59, TopicState.New), TopicStates.Assess(records, null, TestAt));
            Assert.Equal(new TopicStanding(59, TopicState.New), TopicStates.Assess(records, null, TestAt.AddMonths(6)));
        }
    }

    // A middle right answer after two right ones in the test, 63 without them
    [Fact]
    public void PracticeAfterTheTest_GoesOnFromTheCorrectedStart()
    {
        var answer = Record(50, TestAt.AddDays(1), true, 2);
        List<LearningRecord> records = [.. Test(true, true), answer];

        Assert.Equal(new TopicStanding(72, TopicState.Building), TopicStates.Assess(records, null, answer.AnsweredAt));
        Assert.Equal(new TopicStanding(63, TopicState.Building), TopicStates.Assess([answer], null, answer.AnsweredAt));
    }

    // Wanted, see modes.md: the low start counts on, only the first practice answer decides
    [Fact]
    public void ALowTest_MakesAWeaknessOnlyWithAWrongPracticeAnswer()
    {
        var start = StartValue.Of(SelfAssessment.Highest);
        var wrong = Record(50, TestAt.AddDays(1), false, 2);

        Assert.Equal(new TopicStanding(51, TopicState.Building), TopicStates.Assess([wrong], null, wrong.AnsweredAt, start));
        Assert.Equal(new TopicStanding(38, TopicState.Weakness), TopicStates.Assess([.. Test(false, false), wrong], null, wrong.AnsweredAt, start));

        foreach (var rating in Enumerable.Range(SelfAssessment.Lowest, SelfAssessment.Highest))
        {
            foreach (var difficulty in new int?[] { null, 1, 2, 3 })
            {
                var right = Record(50, TestAt.AddDays(1), true, difficulty);
                var standing = TopicStates.Assess([.. Test(false, false), right], null, right.AnsweredAt, StartValue.Of(rating));
                Assert.Equal(TopicState.Building, standing.State);
            }
        }
    }

    // A session's result stays as the user saw it
    [Fact]
    public void ATestAfterTheFirstCountedAnswer_ComesTooLate()
    {
        var answer = Record(50, TestAt.AddDays(-1), true, 2);
        List<LearningRecord> late = [answer, .. Test(false, false)];
        Assert.Equal(TopicStates.Assess([answer], null, Now), TopicStates.Assess(late, null, Now));

        var introduction = TopicIntroduction.Create(Alice, Topic, Guid.NewGuid(), TestAt.AddDays(1));
        Assert.Equal(45, TopicStates.Assess(late, introduction, Now).Mastery);
    }

    [Fact]
    public void AFlaggedQuestion_CorrectsNothing()
    {
        var records = Test(true, false);
        var flagged = new Dictionary<Guid, DateTime> { [records[1].ItemId] = DateTime.MaxValue };

        Assert.Equal(53, TopicStates.Assess(records, null, Now).Mastery);
        Assert.Equal(59, TopicStates.Assess(records, null, Now, excludedUntil: flagged).Mastery);

        var carry = MasteryCarry.Fold(null, Alice, Topic, records, null, flagged);
        Assert.Equal(59, TopicStates.Assess([], null, Now, carry: carry).Mastery);
    }

    [Fact]
    public void ThePastStanding_KnowsTheTestOnlyOnceItWasTaken()
    {
        var records = Test(true, true);

        Assert.Equal(50, MasteryChange.At(records, null, TestAt.AddMinutes(-1))!.Mastery);
        Assert.Equal(62, MasteryChange.At(records, null, TestAt.AddHours(1))!.Mastery);
    }

    // Two right answers are secure only from the corrected start
    [Fact]
    public void ADecayedTopic_StartsFromTheTestToo()
    {
        List<LearningRecord> practice = [Record(50, TestAt.AddDays(1), true, 3), Record(51, TestAt.AddDays(1), true, 2)];
        List<LearningRecord> records = [.. Test(true, true), .. practice];

        Assert.Null(TopicStates.Decayed(practice, null, Now));
        Assert.Equal(81, TopicStates.Decayed(records, null, Now)!.MasteryAtLastAnswer);
    }

    public static TheoryData<int, int, bool> Expiries()
    {
        var data = new TheoryData<int, int, bool>();
        for (var gone = 1; gone <= Mixed().Count; gone++)
        {
            foreach (var portion in new[] { 1, 2, 7 })
            {
                data.Add(gone, portion, false);
                data.Add(gone, portion, true);
            }
        }

        return data;
    }

    // Expired in any portions, also in the middle of the short test, the value stays the same
    [Theory]
    [MemberData(nameof(Expiries))]
    public void ExpiredAnswers_LeaveTheCorrectedStart(int gone, int portion, bool introduced)
    {
        var records = Mixed();
        var introduction = introduced ? TopicIntroduction.Create(Alice, Topic, Guid.NewGuid(), TestAt.AddDays(2)) : null;
        for (var rating = SelfAssessment.Lowest; rating <= SelfAssessment.Highest; rating++)
        {
            var start = StartValue.Of(rating);
            MasteryCarry? carry = null;
            foreach (var chunk in records.Take(gone).Chunk(portion))
            {
                carry = MasteryCarry.Fold(carry, Alice, Topic, chunk, introduction, start: start);
            }

            var rest = records[gone..];
            foreach (var now in new[] { TestAt.AddDays(6), Now, Now.AddMonths(12) })
            {
                Assert.Equal(
                    TopicStates.Assess(records, introduction, now, start),
                    TopicStates.Assess(rest, introduction, now, start, carry));
                Assert.Equal(
                    TopicStates.Decayed(records, introduction, now, start),
                    TopicStates.Decayed(rest, introduction, now, start, carry));
            }
        }
    }

    [Fact]
    public void AnExpiredTest_AloneIntroducesNothing_AndKeepsTheStart()
    {
        var records = Test(true, true, false);
        for (var gone = 1; gone <= records.Count; gone++)
        {
            var carry = MasteryCarry.Fold(null, Alice, Topic, records[..gone], null);

            Assert.Null(carry.Value);
            Assert.Equal(new TopicStanding(57, TopicState.New), TopicStates.Assess(records[gone..], null, Now.AddMonths(12), carry: carry));
        }
    }

    // Three in the test, four after it and one more short test answer too late
    private static List<LearningRecord> Mixed() =>
    [
        .. Test(true, false, true),
        Record(50, TestAt.AddDays(1), true, 2),
        Record(51, TestAt.AddDays(3), false, 3),
        Record(52, TestAt.AddDays(4), false, 1, Mode.Placement),
        Record(53, TestAt.AddDays(5), true, 3),
        Record(54, TestAt.AddDays(6), true, 1),
    ];

    private static int StartAfter(int rating, params bool[] answers)
    {
        var assessment = rating == 0 ? null : SelfAssessment.Create(Alice, Topic, rating, TestAt.AddMinutes(-5));
        var standing = TopicStates.Assess(Test(answers), null, Now, StartValue.Of(assessment));

        Assert.Equal(TopicState.New, standing.State);
        return standing.Mastery;
    }

    private static List<LearningRecord> Test(params bool[] answers) =>
        [.. answers.Select((correct, index) => Record(index + 1, TestAt.AddMinutes(index), correct, 2, Mode.Placement))];

    private static LearningRecord Record(int number, DateTime answeredAt, bool correct, int? difficulty, Mode source = Mode.Practice) =>
        LearningRecord.Create(
            new Guid(number, 0, 0, new byte[8]), Alice, Topic, new Guid(number, 1, 0, new byte[8]), null, correct, difficulty, null,
            source, answeredAt);
}