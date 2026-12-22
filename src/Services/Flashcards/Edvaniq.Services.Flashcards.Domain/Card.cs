using Edvaniq.BuildingBlocks.Domain;

namespace Edvaniq.Services.Flashcards.Domain;

// A question on the front and its answer on the back, for one topic of one user.
public sealed class Card : IOwnedByUser
{
    // As long as the longest card Content generates.
    public const int FrontMaxLength = 500;

    public const int BackMaxLength = 1000;

    private Card(Guid id, string ownerId, Guid topicId, string front, string back, DateTime createdAt)
    {
        Id = id;
        OwnerId = ownerId;
        TopicId = topicId;
        Front = front;
        Back = back;
        CreatedAt = createdAt;
    }

    public Guid Id { get; private set; }

    public string OwnerId { get; private set; }

    // Knowledge's id of the topic, only a reference.
    public Guid TopicId { get; private set; }

    public string Front { get; private set; }

    public string Back { get; private set; }

    // UTC.
    public DateTime CreatedAt { get; private set; }

    public static Card Create(Guid id, string ownerId, Guid topicId, string front, string back, DateTime createdAt) =>
        new(id, ownerId, topicId, front, back, createdAt);
}