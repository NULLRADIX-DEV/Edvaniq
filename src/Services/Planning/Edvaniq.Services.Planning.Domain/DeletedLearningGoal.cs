using Edvaniq.BuildingBlocks.Domain;

namespace Edvaniq.Services.Planning.Domain;

// A learning goal the user deleted, Content and Knowledge ask for it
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

    // UTC, taken before the commit.
    public DateTime DeletedAt { get; private set; }

    // The user wants the cards they wrote gone too.
    public bool DeleteOwnCards { get; private set; }

    // Without a choice the cards stay.
    public static DeletedLearningGoal Of(string ownerId, Guid learningGoalId, DateTime deletedAt, bool? deleteOwnCards = null) =>
        new(ownerId, learningGoalId, deletedAt, deleteOwnCards ?? false);
}