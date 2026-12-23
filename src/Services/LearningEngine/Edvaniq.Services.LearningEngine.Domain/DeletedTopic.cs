using Edvaniq.BuildingBlocks.Domain;

namespace Edvaniq.Services.LearningEngine.Domain;

// A topic Knowledge named as deleted, late events must not bring its learning state back
public sealed class DeletedTopic : IOwnedByUser
{
    private DeletedTopic(string ownerId, Guid topicId, DateTime deletedAt)
    {
        OwnerId = ownerId;
        TopicId = topicId;
        DeletedAt = deletedAt;
    }

    public string OwnerId { get; private set; }

    public Guid TopicId { get; private set; }

    // UTC, when this service first heard of it
    public DateTime DeletedAt { get; private set; }

    // True once the second look is done
    public bool Swept { get; private set; }

    public static DeletedTopic Of(string ownerId, Guid topicId, DateTime deletedAt) => new(ownerId, topicId, deletedAt);

    public void MarkSwept() => Swept = true;
}