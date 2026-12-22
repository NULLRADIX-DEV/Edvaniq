using Edvaniq.BuildingBlocks.Domain;

namespace Edvaniq.Services.Flashcards.Domain;

// A topic of Knowledge without its name, from TopicsChanged or asked for when the user adds a card.
public sealed class KnownTopic : IOwnedByUser
{
    private KnownTopic(string ownerId, Guid topicId, Guid learningGoalId, bool hidden, DateTime asOf)
    {
        OwnerId = ownerId;
        TopicId = topicId;
        LearningGoalId = learningGoalId;
        Hidden = hidden;
        AsOf = asOf;
    }

    public Guid TopicId { get; private set; }

    public string OwnerId { get; private set; }

    public Guid LearningGoalId { get; private set; }

    public bool Hidden { get; private set; }

    // UTC. An older event or answer changes nothing.
    public DateTime AsOf { get; private set; }

    public static KnownTopic Create(string ownerId, Guid topicId, Guid learningGoalId, bool hidden, DateTime asOf) =>
        new(ownerId, topicId, learningGoalId, hidden, Microseconds.Of(asOf));

    public bool IsOlderThan(DateTime asOf) => Microseconds.Of(asOf) > AsOf;

    public void Update(Guid learningGoalId, bool hidden, DateTime asOf)
    {
        if (!IsOlderThan(asOf))
        {
            return;
        }

        LearningGoalId = learningGoalId;
        Hidden = hidden;
        AsOf = Microseconds.Of(asOf);
    }
}