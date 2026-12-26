namespace Edvaniq.Services.Planning.Domain;

// #546: a goal deleted after the backup, the restored database has no trace of it or its user
public sealed class OwnerlessGoalDeletion
{
    private OwnerlessGoalDeletion(Guid learningGoalId, DateTime deletedAt, bool deleteOwnCards)
    {
        LearningGoalId = learningGoalId;
        DeletedAt = deletedAt;
        DeleteOwnCards = deleteOwnCards;
    }

    public Guid LearningGoalId { get; private set; }

    public DateTime DeletedAt { get; private set; }

    public bool DeleteOwnCards { get; private set; }

    public static OwnerlessGoalDeletion Of(Guid learningGoalId, DateTime deletedAt, bool deleteOwnCards) =>
        new(learningGoalId, deletedAt, deleteOwnCards);
}