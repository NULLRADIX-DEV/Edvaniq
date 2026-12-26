using System.Linq.Expressions;

using Edvaniq.BuildingBlocks.Domain;

namespace Edvaniq.Services.LearningEngine.Domain;

// A reported item or a card that started over, its answers stay stored but don't all count
public sealed class FlaggedItem : IOwnedByUser
{
    // The one rule for flagged, the queries use it too
    public static readonly Expression<Func<FlaggedItem, bool>> IsFlagged =
        item => item.ReleasedAt == null || item.FlaggedAt > item.ReleasedAt;

    private static readonly Func<FlaggedItem, bool> Flagged = IsFlagged.Compile();

    private FlaggedItem(string ownerId, Guid itemId, Guid topicId, DateTime flaggedAt, DateTime? releasedAt, DateTime? resetAt)
    {
        OwnerId = ownerId;
        ItemId = itemId;
        TopicId = topicId;
        FlaggedAt = flaggedAt;
        ReleasedAt = releasedAt;
        ResetAt = resetAt;
    }

    public string OwnerId { get; private set; }

    public Guid ItemId { get; private set; }

    // Where the item was when last flagged, older answers may sit on another topic
    public Guid TopicId { get; private set; }

    public DateTime FlaggedAt { get; private set; }

    // Null until the team releases the item for the first time
    public DateTime? ReleasedAt { get; private set; }

    // When the card last got a new text or was deleted, says nothing about a report
    public DateTime? ResetAt { get; private set; }

    // Answers up to and including this time don't count
    public DateTime? ExcludedUntil => Flagged(this) ? DateTime.MaxValue : ResetAt;

    public static FlaggedItem Create(string ownerId, Guid itemId, Guid topicId, DateTime flaggedAt, DateTime? releasedAt = null, DateTime? resetAt = null) =>
        new(ownerId, itemId, topicId, Stored(flaggedAt), releasedAt is { } released ? Stored(released) : null, resetAt is { } reset ? Stored(reset) : null);

    public static Dictionary<Guid, DateTime> Exclusions(IEnumerable<FlaggedItem> itemsOfOneUser) =>
        itemsOfOneUser.Where(item => item.ExcludedUntil is not null).ToDictionary(item => item.ItemId, item => item.ExcludedUntil!.Value);

    // Only ever moves forward, the order of the events and repeats don't matter
    public void Take(Guid topicId, DateTime flaggedAt, DateTime? releasedAt, DateTime? resetAt = null)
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

        if (resetAt is { } reset && (ResetAt is not { } before || Stored(reset) > before))
        {
            ResetAt = Stored(reset);
        }
    }

    // For a card whose topic was deleted while answers on another one remain
    public void MoveTo(Guid topicId) => TopicId = topicId;

    // Rounded like the column, or the sender's rounded flag could end up after its release
    private static DateTime Stored(DateTime time) =>
        new((time.Ticks + (TimeSpan.TicksPerMicrosecond / 2)) / TimeSpan.TicksPerMicrosecond * TimeSpan.TicksPerMicrosecond, DateTimeKind.Utc);
}