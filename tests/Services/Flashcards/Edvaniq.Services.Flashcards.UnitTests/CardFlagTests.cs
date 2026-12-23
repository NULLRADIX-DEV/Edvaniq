using Edvaniq.Services.Flashcards.Domain;

namespace Edvaniq.Services.Flashcards.UnitTests;

// #473: only the first flag counts, a later one keeps its time and reason and says so.
public class CardFlagTests
{
    // Seven ticks more than the database can keep.
    private static readonly DateTime Now = new DateTime(2026, 12, 22, 9, 0, 0, DateTimeKind.Utc).AddTicks(7);

    [Fact]
    public void FirstFlag_SetsTimeAndReason_ASecondKeepsThem()
    {
        var card = Card.Create(Guid.NewGuid(), "alice", Guid.NewGuid(), "Was spaltet Licht?", "Wasser", Now);
        Assert.Null(card.FlaggedAt);

        Assert.True(card.Flag(Now, ReportReason.Wrong));
        Assert.False(card.Flag(Now.AddHours(1), ReportReason.Inappropriate));

        Assert.Equal(Now.AddTicks(-7), card.FlaggedAt);
        Assert.Equal(ReportReason.Wrong, card.ReportReason);
        Assert.Equal(DateTimeKind.Utc, card.FlaggedAt!.Value.Kind);
    }

    [Fact]
    public void Release_KeepsHistoryAndPause_AndTheCardMayBeFlaggedAgain()
    {
        var card = Card.Create(Guid.NewGuid(), "alice", Guid.NewGuid(), "Was spaltet Licht?", "Wasser", Now);
        card.Review(CardRating.Good, Now);
        card.SetSuspended(true);
        card.Flag(Now, ReportReason.Wrong);
        var (due, count, version) = (card.DueOn, card.ReviewCount, card.Version);

        card.Release();

        Assert.Equal((null, null), (card.FlaggedAt, card.ReportReason));
        Assert.Equal((due, count, true, version + 1), (card.DueOn, card.ReviewCount, card.Suspended, card.Version));
        Assert.True(card.Flag(Now, ReportReason.Inappropriate));
    }

    // Same or earlier than the release would lose against it in LearningEngine.
    [Theory]
    [InlineData(0)]
    [InlineData(-3600)]
    public void FlagAfterARelease_IsAlwaysLater(int seconds)
    {
        var card = Card.Create(Guid.NewGuid(), "alice", Guid.NewGuid(), "Was spaltet Licht?", "Wasser", Now);
        var releasedAt = Now.AddTicks(-7);

        card.Flag(releasedAt.AddSeconds(seconds), null, releasedAt);

        Assert.Equal(releasedAt.AddMicroseconds(1), card.FlaggedAt);
        Assert.True(ReportDecision.Of(card, ReportVerdict.Released, releasedAt).DecidedAt > card.FlaggedAt);
    }
}