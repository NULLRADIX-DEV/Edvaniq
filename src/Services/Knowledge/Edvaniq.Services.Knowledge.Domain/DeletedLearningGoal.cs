using Edvaniq.BuildingBlocks.Domain;

namespace Edvaniq.Services.Knowledge.Domain;

// A learning goal the user deleted (#541), so a late analysis can't bring its topics back
public sealed class DeletedLearningGoal : IOwnedByUser
{
    private DeletedLearningGoal(string ownerId, Guid learningGoalId, DateTime deletedAt, bool deleteOwnCards)
    {
        OwnerId = ownerId;
        LearningGoalId = learningGoalId;
        DeletedAt = deletedAt;
        DeleteOwnCards = deleteOwnCards;
    }

    public Guid LearningGoalId { get; private set; }

    public string OwnerId { get; private set; }

    // UTC, when this service deleted the topics.
    public DateTime DeletedAt { get; private set; }

    // The user's choice, topics found later go the same way.
    public bool DeleteOwnCards { get; private set; }

    // True once the second look is done.
    public bool Swept { get; private set; }

    public static DeletedLearningGoal Of(string ownerId, Guid learningGoalId, DateTime deletedAt, bool deleteOwnCards) =>
        new(ownerId, learningGoalId, deletedAt, deleteOwnCards);

    public void MarkSwept() => Swept = true;
}