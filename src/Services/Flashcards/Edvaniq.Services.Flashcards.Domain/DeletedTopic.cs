using Edvaniq.BuildingBlocks.Domain;

namespace Edvaniq.Services.Flashcards.Domain;

// Keeps late events from bringing a deleted topic or its cards back.
public sealed class DeletedTopic : IOwnedByUser
{
    // The broker keeps an event for 7 days at most.
    public const int RetentionDays = 30;

    private DeletedTopic(string ownerId, Guid topicId, DateTime deletedAt)
    {
        OwnerId = ownerId;
        TopicId = topicId;
        DeletedAt = deletedAt;
    }

    public Guid TopicId { get; private set; }

    public string OwnerId { get; private set; }

    // UTC.
    public DateTime DeletedAt { get; private set; }

    public static DeletedTopic Of(string ownerId, Guid topicId, DateTime deletedAt) => new(ownerId, topicId, deletedAt);
}