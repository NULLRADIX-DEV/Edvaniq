using Edvaniq.Services.LearningEngine.Domain;

namespace Edvaniq.Services.LearningEngine.UnitTests;

// A42: cards move the mastery, but less than any question
public sealed class CardMasteryTests
{
    private const string Alice = "alice";

    private static readonly Guid Topic = Guid.NewGuid();
    private static readonly DateTime Start = new(2025, 9, 1, 8, 0, 0, DateTimeKind.Utc);
    private static readonly TopicIntroduction Introduction = TopicIntroduction.Create(Alice, Topic, Guid.NewGuid(), Start);

    public static TheoryData<int, int, bool> Splits()
    {
        var data = new TheoryData<int, int, bool>();
        for (var split = 0; split <= Mixed().Count; split++)
        {
            foreach (var portion in new[] { 1, 3 })
            {
                data.Add(split, portion, false);
                data.Add(split, portion, true);
            }
        }

        return data;
    }

    [Theory]
    [InlineData(CardRating.Again, 47.5)]
    [InlineData(CardRating.Hard, 52.5)]
    [InlineData(CardRating.Good, 52.5)]
    [InlineData(CardRating.Easy, 52.5)]
    public void OneRating_MovesATwentiethOfTheWay(CardRating rating, double expected) =>
        Assert.Equal(expected, Mastery.Of([Card(rating, Start)], Start), tolerance: 1e-9);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SameResult_MovesLessThanAnyQuestion_WhereverTheTopicStands(bool correct)
    {
        foreach (var start in new[] { 5.0, 30, 50, 80, 95 })
        {
            var card = Math.Abs(Mastery.Of([Card(correct ? CardRating.Good : CardRating.Again, Start)], Start, start) - start);
            Assert.True(card > 0);
            foreach (var difficulty in new int?[] { null, 1, 2, 3 })
            {
                Assert.True(card < Math.Abs(Mastery.Of([Question(correct, Start, difficulty)], Start, start) - start));
            }
        }
    }

    [Fact]
    public void TenGoodCards_DontMakeATopicSecure()
    {
        var cards = Enumerable.Range(0, 10).Select(minute => Card(CardRating.Good, Start.AddMinutes(minute))).ToList();

        Assert.Equal(new TopicStanding(70, TopicState.Building), TopicStates.Assess(cards, Introduction, Start.AddMinutes(9)));
    }

    [Fact]
    public void CardsAlone_DontIntroduceATopic()
    {
        var card = Card(CardRating.Good, Start);
        var now = Start.AddDays(1);
        var question = Question(true, now, 2);

        Assert.Equal(new TopicStanding(50, TopicState.New), TopicStates.Assess([card], null, now));
        Assert.Null(TopicStates.Decayed([card], null, now));

        // The first question does, cards count from there on
        Assert.Equal(TopicStates.Assess([question], null, now), TopicStates.Assess([card, question], null, now));
        var later = Card(CardRating.Again, now.AddMinutes(1));
        Assert.Equal(59, TopicStates.Assess([card, question, later], null, later.AnsweredAt).Mastery);
    }

    [Fact]
    public void CardsBeforeTheUnit_DontCount_LaterOnesDo()
    {
        var before = Card(CardRating.Good, Start.AddDays(-1));
        var after = Card(CardRating.Good, Start.AddDays(1));

        Assert.Equal(new TopicStanding(50, TopicState.Building), TopicStates.Assess([before], Introduction, Start));
        Assert.Equal(new TopicStanding(53, TopicState.Building), TopicStates.Assess([before, after], Introduction, after.AnsweredAt));
    }

    [Fact]
    public void RecentErrors_LookAtQuestionsOnly()
    {
        var questions = Enumerable.Range(0, 4).Select(minute => Question(true, Start.AddMinutes(minute), 3)).ToList();
        var failedCards = Enumerable.Range(10, 3).Select(minute => Card(CardRating.Again, Start.AddMinutes(minute)));
        var now = Start.AddMinutes(20);

        Assert.NotEqual(TopicState.Weakness, TopicStates.Assess([.. questions, .. failedCards], null, now).State);

        // Good cards don't push two wrong answers out of the window
        LearningRecord[] wrong = [Question(false, Start.AddMinutes(5), 1), Question(false, Start.AddMinutes(6), 1)];
        var goodCards = Enumerable.Range(10, 3).Select(minute => Card(CardRating.Good, Start.AddMinutes(minute)));
        var standing = TopicStates.Assess([.. questions, .. wrong, .. goodCards], null, now);
        Assert.True(standing.Mastery >= TopicStates.WeakBelow);
        Assert.Equal(TopicState.Weakness, standing.State);
    }

    // Any split into expired and kept records gives what all of them give
    [Theory]
    [MemberData(nameof(Splits))]
    public void FoldedCards_GiveTheSameStanding_AsAllRecords(int split, int portion, bool introduced)
    {
        var introduction = introduced ? TopicIntroduction.Create(Alice, Topic, Guid.NewGuid(), Start.AddDays(3)) : null;
        var records = Mixed();
        MasteryCarry? carry = null;
        foreach (var chunk in records.Take(split).Chunk(portion))
        {
            carry = MasteryCarry.Fold(carry, Alice, Topic, chunk, introduction);
        }

        var rest = records.Skip(split).ToList();
        var shuffled = records.ToArray();
        new Random(split).Shuffle(shuffled);
        var last = records[^1].AnsweredAt;
        foreach (var now in new[] { last, last.AddDays(3), last.AddDays(40), last.AddMonths(13) })
        {
            var expected = TopicStates.Assess(records, introduction, now);
            Assert.Equal(expected, TopicStates.Assess(shuffled, introduction, now));
            Assert.Equal(expected, TopicStates.Assess(rest, introduction, now, carry: carry));
            Assert.Equal(TopicStates.Decayed(records, introduction, now), TopicStates.Decayed(rest, introduction, now, carry: carry));
        }

        Assert.Equal(LearningRecord.Latest(records), LearningRecord.Latest(rest, carry));
    }

    [Fact]
    public void OnlyCardsExpired_TheirValueStays_WithoutAQuestionResult()
    {
        var card = Card(CardRating.Good, Start.AddDays(1));
        var carry = MasteryCarry.Fold(null, Alice, Topic, [card], Introduction);
        var unlearned = MasteryCarry.Fold(null, Alice, Topic, [card], null);

        Assert.Equal((52.5, null, null), (Math.Round(carry.Value!.Value, 9), carry.LastCorrect, carry.PreviousCorrect));
        Assert.Equal(new TopicStanding(53, TopicState.Building), TopicStates.Assess([], Introduction, card.AnsweredAt, carry: carry));
        Assert.Null(unlearned.Value);
        Assert.Equal(new TopicStanding(50, TopicState.New), TopicStates.Assess([], null, card.AnsweredAt, carry: unlearned));
    }

    // Cards before the first question, in between, two at once and at the end
    private static List<LearningRecord> Mixed()
    {
        List<LearningRecord> records =
        [
            Card(CardRating.Good, Start),
            Card(CardRating.Again, Start.AddDays(1)),
            Question(true, Start.AddDays(2), 3),
            Card(CardRating.Easy, Start.AddDays(4)),
            Question(true, Start.AddDays(5), 3),
            Question(true, Start.AddDays(5), null),
            Card(CardRating.Hard, Start.AddDays(5)),
            Question(true, Start.AddDays(6), 3),
            Question(false, Start.AddDays(7), 1),
            Card(CardRating.Good, Start.AddDays(8)),
            Question(false, Start.AddDays(9), 1),
            Card(CardRating.Good, Start.AddDays(10)),
            Card(CardRating.Good, Start.AddDays(11)),
        ];
        return [.. records.OrderBy(record => record.AnsweredAt).ThenBy(record => record.AnswerId)];
    }

    private static LearningRecord Card(CardRating rating, DateTime answeredAt) =>
        LearningRecord.Create(
            Guid.NewGuid(), Alice, Topic, Guid.NewGuid(), null, rating != CardRating.Again, null, 3000, null, Mode.Practice, answeredAt, rating);

    private static LearningRecord Question(bool correct, DateTime answeredAt, int? difficulty) =>
        LearningRecord.Create(Guid.NewGuid(), Alice, Topic, Guid.NewGuid(), null, correct, difficulty, 3000, null, Mode.Practice, answeredAt);
}