using Edvaniq.BuildingBlocks.Domain;

namespace Edvaniq.Services.LearningEngine.Domain;

// A question or card its user reported, answers on it stay stored but count for nothing
public sealed class FlaggedItem : IOwnedByUser
{
    private FlaggedItem(string ownerId, Guid itemId, Guid topicId, DateTime flaggedAt)
    {
        OwnerId = ownerId;
        ItemId = itemId;
        TopicId = topicId;
        FlaggedAt = flaggedAt;
    }

    public string OwnerId { get; private set; }

    public Guid ItemId { get; private set; }

    // Where the item was when flagged, older answers may sit on another topic
    public Guid TopicId { get; private set; }

    public DateTime FlaggedAt { get; private set; }

    public static FlaggedItem Create(string ownerId, Guid itemId, Guid topicId, DateTime flaggedAt) =>
        new(ownerId, itemId, topicId, DateTime.SpecifyKind(flaggedAt, DateTimeKind.Utc));
}