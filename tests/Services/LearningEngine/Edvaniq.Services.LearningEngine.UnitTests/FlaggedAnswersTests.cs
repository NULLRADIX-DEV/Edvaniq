using Edvaniq.Services.LearningEngine.Domain;

namespace Edvaniq.Services.LearningEngine.UnitTests;

// A84: answers on flagged items count as if they had never been given
public sealed class FlaggedAnswersTests
{
    private const string Alice = "alice";

    private static readonly Guid Topic = Guid.NewGuid();
    private static readonly Guid Flagged = Guid.NewGuid();
    private static readonly DateTime Start = new(2025, 9, 1, 8, 0, 0, DateTimeKind.Utc);
    private static readonly HashSet<Guid> Flags = [Flagged];

    public static TheoryData<int, bool> Splits()
    {
        var data = new TheoryData<int, bool>();
        for (var split = 0; split <= Answers().Count; split++)
        {
            data.Add(split, false);
            data.Add(split, true);
        }

        return data;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FlaggedAnswers_LeaveMasteryStateAndDecay(bool introduced)
    {
        var introduction = introduced ? Introduction(Start.AddDays(4)) : null;
        var records = Answers();
        var without = records.Where(record => record.ItemId != Flagged).ToList();

        foreach (var now in Times(records))
        {
            Assert.Equal(TopicStates.Assess(without, introduction, now), TopicStates.Assess(records, introduction, now, excludedItemIds: Flags));
            Assert.Equal(TopicStates.Decayed(without, introduction, now), TopicStates.Decayed(records, introduction, now, excludedItemIds: Flags));
            Assert.Equal(MasteryChange.At(without, introduction, now), MasteryChange.At(records, introduction, now, excludedItemIds: Flags));
        }

        var last = records[^1].AnsweredAt;
        Assert.NotEqual(TopicStates.Assess(records, introduction, last), TopicStates.Assess(records, introduction, last, excludedItemIds: Flags));
    }

    // Flagged before its answers expire, the item stays out of the carry at every split
    [Theory]
    [MemberData(nameof(Splits))]
    public void FoldedRecords_LeaveFlaggedAnswersOut(int split, bool introduced)
    {
        var introduction = introduced ? Introduction(Start.AddDays(4)) : null;
        var records = Answers();
        MasteryCarry? carry = null;
        foreach (var chunk in records.Take(split).Chunk(2))
        {
            carry = MasteryCarry.Fold(carry, Alice, Topic, chunk, introduction, Flags);
        }

        var rest = records.Skip(split).ToList();
        foreach (var now in Times(records))
        {
            Assert.Equal(
                TopicStates.Assess(records, introduction, now, excludedItemIds: Flags),
                TopicStates.Assess(rest, introduction, now, carry: carry, excludedItemIds: Flags));
            Assert.Equal(
                TopicStates.Decayed(records, introduction, now, excludedItemIds: Flags),
                TopicStates.Decayed(rest, introduction, now, carry: carry, excludedItemIds: Flags));
        }

        // The client waits for its answer to arrive, counted or not
        Assert.Equal(LearningRecord.Latest(records), LearningRecord.Latest(rest, carry));
    }

    [Fact]
    public void OnlyFlaggedAnswers_TheTopicIsNew_AlsoOnceTheyExpired()
    {
        var records = new[] { Record(Start, false, 2, Flagged), Record(Start.AddDays(1), false, 2, Flagged) };
        var now = Start.AddMonths(13);
        var carry = MasteryCarry.Fold(null, Alice, Topic, records, null, Flags);

        Assert.Equal(new TopicStanding(50, TopicState.New), TopicStates.Assess(records, null, now, excludedItemIds: Flags));
        Assert.Equal(new TopicStanding(50, TopicState.New), TopicStates.Assess([], null, now, carry: carry, excludedItemIds: Flags));
        Assert.Null(TopicStates.Decayed([], null, now, carry: carry, excludedItemIds: Flags));
        Assert.Equal(records[1].AnswerId, carry.LastAnswerId);
    }

    // An answer after such a carry starts from 50 like a first one
    [Fact]
    public void AnswerAfterAFlaggedCarry_CountsLikeTheFirst()
    {
        var carry = MasteryCarry.Fold(null, Alice, Topic, [Record(Start, false, 2, Flagged)], null, Flags);
        var answer = Record(Start.AddMonths(13), true, 2);

        Assert.Equal(
            TopicStates.Assess([answer], null, answer.AnsweredAt),
            TopicStates.Assess([answer], null, answer.AnsweredAt, carry: carry, excludedItemIds: Flags));
    }

    [Fact]
    public void FinishedUnit_StaysFinished_WhenAllItsAnswersAreFlagged()
    {
        var records = new[] { Record(Start.AddDays(1), false, 2, Flagged) };

        var standing = TopicStates.Assess(records, Introduction(Start), Start.AddDays(1), excludedItemIds: Flags);

        Assert.Equal(new TopicStanding(50, TopicState.Building), standing);
    }

    // Folded under rule 4 nothing knew about flags, those answers are in for good
    [Fact]
    public void CarryFromBeforeTheFlags_StaysAsItIs()
    {
        var fold = new MasteryFold(83.25, Start, LastCorrect: true, PreviousCorrect: false);
        var lastAnswer = Guid.NewGuid();
        var carry = MasteryCarry.Restore(Alice, Topic, fold, lastAnswer, ruleVersion: 4);

        foreach (var now in new[] { Start, Start.AddDays(10), Start.AddDays(90), Start.AddMonths(13) })
        {
            Assert.Equal(
                TopicStates.Assess([], null, now, carry: carry),
                TopicStates.Assess([], null, now, carry: carry, excludedItemIds: Flags));
        }

        Assert.Equal(new TopicStanding(83, TopicState.Secure), TopicStates.Assess([], null, Start, carry: carry, excludedItemIds: Flags));
        Assert.Equal(new TopicStanding(42, TopicState.Weakness), TopicStates.Assess([], null, Start.AddDays(90), carry: carry, excludedItemIds: Flags));
        Assert.Equal(fold, carry.FoldFor(null));
        Assert.Equal((lastAnswer, 4), (carry.LastAnswerId, carry.RuleVersion));
    }

    private static IEnumerable<DateTime> Times(List<LearningRecord> records)
    {
        var last = records[^1].AnsweredAt;
        return [last, last.AddDays(3), last.AddDays(40), last.AddMonths(13)];
    }

    // The flagged item comes first, last and in between, right and wrong
    private static List<LearningRecord> Answers() =>
    [
        Record(Start, false, 3, Flagged),
        Record(Start.AddDays(2), true, 2),
        Record(Start.AddDays(5), true, 3),
        Record(Start.AddDays(6), false, 1, Flagged),
        Record(Start.AddDays(30), true, 3),
        Record(Start.AddDays(31), true, null),
        Record(Start.AddDays(32), false, 2),
        Record(Start.AddDays(33), true, 3),
        Record(Start.AddDays(34), true, 3),
        Record(Start.AddDays(35), false, 3, Flagged),
    ];

    private static TopicIntroduction Introduction(DateTime at) => TopicIntroduction.Create(Alice, Topic, Guid.NewGuid(), at);

    private static LearningRecord Record(DateTime answeredAt, bool correct, int? difficulty, Guid? item = null) =>
        LearningRecord.Create(Guid.NewGuid(), Alice, Topic, item ?? Guid.NewGuid(), null, correct, difficulty, 3000, null, Mode.Practice, answeredAt);
}