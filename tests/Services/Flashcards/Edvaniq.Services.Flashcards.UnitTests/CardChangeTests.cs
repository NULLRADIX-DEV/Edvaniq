using Edvaniq.Services.Flashcards.Domain;

namespace Edvaniq.Services.Flashcards.UnitTests;

// #433: what a change keeps of the history, and that each one raises the version.
public class CardChangeTests
{
    private static readonly DateTime Noon = new(2027, 1, 4, 11, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void OtherTopic_KeepsTheHistory()
    {
        var card = Learned();
        var before = Schedule(card);
        var topic = Guid.NewGuid();

        card.MoveTo(topic);

        Assert.Equal(topic, card.TopicId);
        Assert.Equal(before, Schedule(card));
    }

    [Fact]
    public void Suspending_AndTakingUpAgain_KeepsTheHistory()
    {
        var card = Learned();
        var before = Schedule(card);

        card.SetSuspended(true);
        Assert.True(card.Suspended);
        Assert.Equal(before, Schedule(card));

        card.SetSuspended(false);
        Assert.False(card.Suspended);
        Assert.Equal(before, Schedule(card));
    }

    // Starting over would give an old review a number that is free again.
    [Fact]
    public void ChangedText_KeepsCountingReviews()
    {
        var card = Learned();

        card.ChangeText("Was spaltet Wasser?", "Strom");

        Assert.Equal((1, 2), (card.ReviewCount, card.NextReviewNumber));
    }

    // The version is the concurrency token, a change without a new one could get lost.
    [Fact]
    public void EveryChange_RaisesTheVersion_ARepeatedOneDoesNot()
    {
        var topic = Guid.NewGuid();
        AssertRaisesOnce(card => card.ChangeText("Neue Frage", "Neue Antwort"));
        AssertRaisesOnce(card => card.MoveTo(topic));
        AssertRaisesOnce(card => card.SetSuspended(true));
        AssertRaisesOnce(card => card.Flag(Noon));

        var reviewed = Learned();
        var before = reviewed.Version;
        reviewed.Review(CardRating.Good, Noon);
        Assert.Equal(before + 1, reviewed.Version);
    }

    private static void AssertRaisesOnce(Action<Card> change)
    {
        var card = Learned();
        var before = card.Version;

        change(card);
        Assert.Equal(before + 1, card.Version);

        change(card);
        Assert.Equal(before + 1, card.Version);
    }

    private static Card Learned()
    {
        var card = Card.Create(Guid.NewGuid(), "alice", Guid.NewGuid(), "Was spaltet Licht?", "Wasser", Noon);
        card.Review(CardRating.Good, Noon);
        return card;
    }

    private static (double?, double?, DateOnly?, DateOnly?, int) Schedule(Card card) =>
        (card.Stability, card.Difficulty, card.LastReviewOn, card.DueOn, card.ReviewCount);
}