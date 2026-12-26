using Edvaniq.Services.LearningEngine.Domain;

namespace Edvaniq.Services.LearningEngine.UnitTests;

// The newest of flag and release decides, whatever order they arrive in
public sealed class FlaggedItemTests
{
    private static readonly Guid Item = Guid.NewGuid();
    private static readonly Guid Topic = Guid.NewGuid();
    private static readonly DateTime Start = new(2026, 12, 23, 9, 0, 0, DateTimeKind.Utc);

    private static readonly Func<FlaggedItem, bool> IsFlagged = FlaggedItem.IsFlagged.Compile();

    private static readonly (DateTime FlaggedAt, DateTime? ReleasedAt)[] Events =
    [
        (Start, null),
        (Start, Start.AddHours(1)),
        (Start.AddHours(2), null),
        (Start.AddHours(2), Start.AddHours(3)),
    ];

    [Theory]
    [InlineData(1, true)]
    [InlineData(2, false)]
    [InlineData(3, true)]
    [InlineData(4, false)]
    public void EveryOrder_AlsoWithRepeats_EndsTheSame(int happened, bool flagged)
    {
        var events = Events[..happened];
        foreach (var order in Orders(events))
        {
            Assert.Equal(flagged, IsFlagged(Arrive(order)));
            Assert.Equal(flagged, IsFlagged(Arrive([.. order, .. order.Reverse()])));
            Assert.All(order, repeated => Assert.Equal(flagged, IsFlagged(Arrive([.. order, repeated]))));
        }
    }

    // A reset carries the card's creation as both report times
    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(2, false)]
    [InlineData(3, true)]
    [InlineData(4, false)]
    public void Reset_LeavesTheReportAsItIs_InEveryOrder(int happened, bool flagged)
    {
        var created = Start.AddDays(-1);
        var (first, last) = (Start.AddMinutes(30), Start.AddHours(5));
        (DateTime, DateTime?, DateTime?)[] resets = [(created, created, first), (created, created, last)];
        var events = Events[..happened].Select(report => (report.FlaggedAt, report.ReleasedAt, (DateTime?)null)).Concat(resets).ToArray();

        foreach (var order in Orders(events))
        {
            var item = FlaggedItem.Create("alice", Item, Topic, order[0].Item1, order[0].Item2, order[0].Item3);
            foreach (var (flaggedAt, releasedAt, resetAt) in order[1..])
            {
                item.Take(Topic, flaggedAt, releasedAt, resetAt);
            }

            Assert.Equal((flagged, last), (IsFlagged(item), item.ResetAt));
            Assert.Equal(flagged ? DateTime.MaxValue : last, item.ExcludedUntil);
        }
    }

    [Fact]
    public void ReleasedItem_ThatNeverStartedOver_ExcludesNothing()
    {
        Assert.Null(Arrive(Events[1]).ExcludedUntil);
        Assert.Empty(FlaggedItem.Exclusions([Arrive(Events[1])]));
    }

    [Fact]
    public void ReleaseWithoutItsFlag_LeavesTheItemCounting()
    {
        Assert.False(IsFlagged(Arrive(Events[1])));
        Assert.True(IsFlagged(Arrive(Events[1], Events[2])));
    }

    // The flag comes with seven digits, the sender's release reads it back with six
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ReleaseRightAfterTheFlag_Wins_HoweverTheSenderRounds(bool senderRoundsUp)
    {
        foreach (var digit in Enumerable.Range(0, 10))
        {
            var exact = Start.AddTicks(120 + digit);
            var rounded = Start.AddTicks(120 + (senderRoundsUp && digit >= 5 ? 10 : 0));
            foreach (var later in new[] { 0, 1, 9 })
            {
                (DateTime, DateTime?)[] events = [(exact, null), (rounded, null), (rounded, exact.AddTicks(later))];
                foreach (var order in Orders(events))
                {
                    Assert.False(IsFlagged(Arrive(order)));
                }
            }
        }
    }

    [Fact]
    public void Topic_IsTheOneOfTheNewestFlag()
    {
        var moved = Guid.NewGuid();
        var item = FlaggedItem.Create("alice", Item, Topic, Start);

        item.Take(moved, Start.AddHours(2), null);
        item.Take(Topic, Start, Start.AddHours(1));

        Assert.Equal((moved, Start.AddHours(2), Start.AddHours(1)), (item.TopicId, item.FlaggedAt, item.ReleasedAt));
    }

    private static FlaggedItem Arrive(params (DateTime FlaggedAt, DateTime? ReleasedAt)[] events)
    {
        var item = FlaggedItem.Create("alice", Item, Topic, events[0].FlaggedAt, events[0].ReleasedAt);
        foreach (var (flaggedAt, releasedAt) in events[1..])
        {
            item.Take(Topic, flaggedAt, releasedAt);
        }

        return item;
    }

    private static IEnumerable<T[]> Orders<T>(T[] items) =>
        items.Length <= 1
            ? [items]
            : Enumerable.Range(0, items.Length).SelectMany(
                first => Orders<T>([.. items[..first], .. items[(first + 1)..]]).Select(rest => (T[])[items[first], .. rest]));
}