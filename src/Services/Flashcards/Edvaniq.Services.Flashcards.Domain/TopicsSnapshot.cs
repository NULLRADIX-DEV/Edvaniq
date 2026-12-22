using Edvaniq.BuildingBlocks.Domain;

namespace Edvaniq.Services.Flashcards.Domain;

// The last state of a goal's topics we took over, only a newer one counts.
public sealed class TopicsSnapshot : IOwnedByUser
{
    private TopicsSnapshot(string ownerId, Guid learningGoalId, DateTime changedAt)
    {
        OwnerId = ownerId;
        LearningGoalId = learningGoalId;
        ChangedAt = changedAt;
    }

    public string OwnerId { get; private set; }

    public Guid LearningGoalId { get; private set; }

    // UTC.
    public DateTime ChangedAt { get; private set; }

    public static TopicsSnapshot Create(string ownerId, Guid learningGoalId, DateTime changedAt) =>
        new(ownerId, learningGoalId, Microseconds.Of(changedAt));

    public bool IsOlderThan(DateTime changedAt) => Microseconds.Of(changedAt) > ChangedAt;

    public void MoveTo(DateTime changedAt) => ChangedAt = Microseconds.Of(changedAt);
}