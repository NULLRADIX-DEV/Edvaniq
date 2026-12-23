using Edvaniq.Services.Planning.Domain;

namespace Edvaniq.Services.Planning.UnitTests;

public sealed class ReviewCardsTests
{
    private static readonly Guid Known = Guid.NewGuid();
    private static readonly Guid Other = Guid.NewGuid();
    private static readonly Guid Fresh = Guid.NewGuid();

    private static readonly Dictionary<Guid, TopicStanding> Standings = new()
    {
        [Known] = new(40, TopicState.Building),
        [Other] = new(90, TopicState.Secure),
        [Fresh] = new(0, TopicState.New),
    };

    [Fact]
    public void NewCards_CountOnlyOnIntroducedTopics()
    {
        var cards = Of(new([new(Known, 5, 2), new(Fresh, 9, 9)], 10));

        Assert.Equal(5, cards.Count);
        Assert.Equal([Known], cards.TopicIds);
    }

    [Fact]
    public void RatedCards_CountOnAnyTopic() => Assert.Equal(3, Of(new([new(Fresh, 9, 6)], 10)).Count);

    [Fact]
    public void NewCardLimit_HoldsForAllTopicsTogether() =>
        Assert.Equal(2 + 1 + 4, Of(new([new(Known, 8, 6), new(Other, 7, 6)], 4)).Count);

    [Fact]
    public void WithoutNewCardsLeft_ATopicWithOnlyNewOnes_IsLeftOut()
    {
        var cards = Of(new([new(Known, 6, 6), new(Other, 1, 0)], 0));

        Assert.Equal(1, cards.Count);
        Assert.Equal([Other], cards.TopicIds);
    }

    [Fact]
    public void WithoutLearningEngine_OnlyRatedCardsAreLeft()
    {
        var cards = ReviewCards.Of(new([new(Known, 5, 3), new(Other, 4, 4)], 10), [Known, Other], standings: null);

        Assert.Equal(2, cards.Count);
        Assert.Equal([Known], cards.TopicIds);
    }

    [Fact]
    public void OtherTopics_DoNotCount() =>
        Assert.Equal(1, ReviewCards.Of(new([new(Known, 1, 0), new(Other, 5, 0)], 10), [Known], Standings).Count);

    private static ReviewCards Of(DueCards due) => ReviewCards.Of(due, [Known, Other, Fresh], Standings);
}