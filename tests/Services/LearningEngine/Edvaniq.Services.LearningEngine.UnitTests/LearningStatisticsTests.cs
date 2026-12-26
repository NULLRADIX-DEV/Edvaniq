using Edvaniq.Services.LearningEngine.Domain;

namespace Edvaniq.Services.LearningEngine.UnitTests;

// #553: answered questions, accuracy and the three strongest and weakest topics
public sealed class LearningStatisticsTests
{
    private static readonly DateTime Monday = new(2026, 12, 21, 9, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void WithoutAnyData_NothingIsMadeUp()
    {
        AssertEmpty(LearningStatistics.Of([]));
        AssertEmpty(LearningStatistics.Of([Topic(1, 50, TopicState.New)]));
    }

    [Theory]
    [InlineData(10, 7, 70)]
    [InlineData(3, 1, 33)]
    [InlineData(3, 2, 67)]
    [InlineData(8, 1, 13)]
    [InlineData(4, 0, 0)]
    [InlineData(4, 4, 100)]
    public void Accuracy_IsTheShareOfRightAnswers_InWholePercent(int answered, int right, int percent)
    {
        var records = Enumerable.Range(0, answered).Select(index => Question(index < right)).ToList();

        // Spread over two topics, it's one number for all of them
        var statistics = LearningStatistics.Of(
            [Topic(1, 60, TopicState.Building, records[..1]), Topic(2, 60, TopicState.Building, records[1..])]);

        Assert.Equal((answered, percent), (statistics.AnsweredQuestions, statistics.AccuracyPercent));
    }

    [Fact]
    public void CardsShortTestsAndExcludedAnswers_DoNotCount()
    {
        var (flagged, reset) = (Question(false), Question(false));
        var excluded = new Dictionary<Guid, DateTime> { [flagged.ItemId] = DateTime.MaxValue, [reset.ItemId] = reset.AnsweredAt };

        var statistics = LearningStatistics.Of(
            [Topic(1, 60, TopicState.Building, [Question(true), flagged, reset, Card(), Question(false, Mode.Placement)])], excluded);

        Assert.Equal((1, 100), (statistics.AnsweredQuestions, statistics.AccuracyPercent));
    }

    [Fact]
    public void SevenTopics_GiveTheThreeHighestAndTheThreeLowest()
    {
        var statistics = LearningStatistics.Of(
        [
            Topic(1, 55), Topic(2, 90, TopicState.Secure), Topic(3, 20, TopicState.Weakness), Topic(4, 70),
            Topic(5, 85, TopicState.Secure), Topic(6, 35, TopicState.Weakness), Topic(7, 60), Topic(8, 5, TopicState.New),
        ]);

        Assert.Equal([(2, 90), (5, 85), (4, 70)], Ranked(statistics.Strongest));
        Assert.Equal([(3, 20), (6, 35), (1, 55)], Ranked(statistics.Weakest));
        Assert.Equal(TopicState.Weakness, statistics.Weakest[0].State);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void FewerThanThreeTopics_GiveAsManyAsThereAre(int count)
    {
        var statistics = LearningStatistics.Of(Enumerable.Range(1, count).Select(id => Topic(id, 50 + id)));

        Assert.Equal(count, statistics.Strongest.Count);
        Assert.Equal(statistics.Strongest.Reverse(), statistics.Weakest);
    }

    [Fact]
    public void SameMastery_AlwaysGivesTheSameOrder()
    {
        var topics = Enumerable.Range(1, 5).Select(id => Topic(id, 60)).ToList();

        foreach (var order in new[] { topics, Enumerable.Reverse(topics) })
        {
            var statistics = LearningStatistics.Of(order);
            Assert.Equal([(1, 60), (2, 60), (3, 60)], Ranked(statistics.Strongest));
            Assert.Equal([(1, 60), (2, 60), (3, 60)], Ranked(statistics.Weakest));
        }
    }

    private static void AssertEmpty(LearningStatistics statistics)
    {
        Assert.Equal((0, null), (statistics.AnsweredQuestions, statistics.AccuracyPercent));
        Assert.Empty(statistics.Strongest);
        Assert.Empty(statistics.Weakest);
    }

    private static (Guid, TopicStanding, IEnumerable<LearningRecord>) Topic(
        int id, int mastery, TopicState state = TopicState.Building, IEnumerable<LearningRecord>? records = null) =>
        (new Guid(id, 0, 0, new byte[8]), new TopicStanding(mastery, state), records ?? []);

    private static IEnumerable<(int, int)> Ranked(IEnumerable<RankedTopic> topics) =>
        topics.Select(topic => (BitConverter.ToInt32(topic.TopicId.ToByteArray()), topic.Mastery));

    private static LearningRecord Question(bool correct, Mode mode = Mode.Practice) =>
        LearningRecord.Create(Guid.NewGuid(), "alice", Guid.Empty, Guid.NewGuid(), null, correct, 2, null, mode, Monday);

    private static LearningRecord Card() => LearningRecord.Create(
        Guid.NewGuid(), "alice", Guid.Empty, Guid.NewGuid(), null, false, null, null, Mode.Practice, Monday, CardRating.Again);
}