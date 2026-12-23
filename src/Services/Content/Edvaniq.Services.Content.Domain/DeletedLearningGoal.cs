using Edvaniq.BuildingBlocks.Domain;

namespace Edvaniq.Services.Content.Domain;

// A learning goal the user deleted (#540), so nothing new gets into it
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

    // UTC, when this service heard of it.
    public DateTime DeletedAt { get; private set; }

    // The user's choice, every document of the goal passes it on.
    public bool DeleteOwnCards { get; private set; }

    // True once the second look is done.
    public bool Swept { get; private set; }

    public static DeletedLearningGoal Of(string ownerId, Guid learningGoalId, DateTime deletedAt, bool deleteOwnCards) =>
        new(ownerId, learningGoalId, deletedAt, deleteOwnCards);

    public void MarkSwept() => Swept = true;
}