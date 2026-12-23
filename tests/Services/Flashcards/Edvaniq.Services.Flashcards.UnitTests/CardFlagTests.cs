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
}