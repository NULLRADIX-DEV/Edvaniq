using System.Linq.Expressions;

using Edvaniq.BuildingBlocks.Domain;

namespace Edvaniq.Services.LearningEngine.Domain;

// A reported question or card, its answers stay stored but don't count until it's released
public sealed class FlaggedItem : IOwnedByUser
{
    // The one rule for flagged, the queries use it too
    public static readonly Expression<Func<FlaggedItem, bool>> IsFlagged =
        item => item.ReleasedAt == null || item.FlaggedAt > item.ReleasedAt;

    private FlaggedItem(string ownerId, Guid itemId, Guid topicId, DateTime flaggedAt, DateTime? releasedAt)
    {
        OwnerId = ownerId;
        ItemId = itemId;
        TopicId = topicId;
        FlaggedAt = flaggedAt;
        ReleasedAt = releasedAt;
    }

    public string OwnerId { get; private set; }

    public Guid ItemId { get; private set; }

    // Where the item was when last flagged, older answers may sit on another topic
    public Guid TopicId { get; private set; }

    public DateTime FlaggedAt { get; private set; }

    // Null until the team releases the item for the first time
    public DateTime? ReleasedAt { get; private set; }

    public static FlaggedItem Create(string ownerId, Guid itemId, Guid topicId, DateTime flaggedAt, DateTime? releasedAt = null) =>
        new(ownerId, itemId, topicId, Stored(flaggedAt), releasedAt is { } released ? Stored(released) : null);

    // Only ever moves forward, the order of the events and repeats don't matter
    public void Take(Guid topicId, DateTime flaggedAt, DateTime? releasedAt)
    {
        var flagged = Stored(flaggedAt);
        if (flagged > FlaggedAt)
        {
            (TopicId, FlaggedAt) = (topicId, flagged);
        }

        if (releasedAt is { } released && (ReleasedAt is not { } last || Stored(released) > last))
        {
            ReleasedAt = Stored(released);
        }
    }

    // For a card whose topic was deleted while answers on another one remain
    public void MoveTo(Guid topicId) => TopicId = topicId;

    // Rounded like the column, or the sender's rounded flag could end up after its release
    private static DateTime Stored(DateTime time) =>
        new((time.Ticks + (TimeSpan.TicksPerMicrosecond / 2)) / TimeSpan.TicksPerMicrosecond * TimeSpan.TicksPerMicrosecond, DateTimeKind.Utc);
}