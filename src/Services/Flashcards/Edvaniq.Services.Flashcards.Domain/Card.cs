using Edvaniq.BuildingBlocks.Domain;

namespace Edvaniq.Services.Flashcards.Domain;

// A question on the front and its answer on the back, for one topic of one user.
public sealed class Card : IOwnedByUser
{
    // As long as the longest card Content generates.
    public const int FrontMaxLength = 500;

    public const int BackMaxLength = 1000;

    private Card(Guid id, string ownerId, Guid topicId, string front, string back, DateTime createdAt, Guid? pairId)
    {
        Id = id;
        OwnerId = ownerId;
        TopicId = topicId;
        Front = front;
        Back = back;
        CreatedAt = createdAt;
        PairId = pairId;
    }

    public Guid Id { get; private set; }

    public string OwnerId { get; private set; }

    // Knowledge's id of the topic, only a reference.
    public Guid TopicId { get; private set; }

    public string Front { get; private set; }

    public string Back { get; private set; }

    // UTC.
    public DateTime CreatedAt { get; private set; }

    // The same for the two directions of one card, null for a card with one direction.
    public Guid? PairId { get; private set; }

    public static Card Create(Guid id, string ownerId, Guid topicId, string front, string back, DateTime createdAt) =>
        new(id, ownerId, topicId, front, back, createdAt, null);

    // Each direction is a card of its own and gets learned on its own.
    public static IReadOnlyList<Card> CreateBothDirections(string ownerId, Guid topicId, string front, string back, DateTime createdAt)
    {
        var pairId = Guid.NewGuid();
        return
        [
            new(Guid.NewGuid(), ownerId, topicId, front, back, createdAt, pairId),
            new(Guid.NewGuid(), ownerId, topicId, back, front, createdAt, pairId),
        ];
    }
}