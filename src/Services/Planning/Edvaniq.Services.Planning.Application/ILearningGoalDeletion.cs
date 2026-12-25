namespace Edvaniq.Services.Planning.Application;

// Deletes a learning goal with everything Planning has on it, see docs/decisions/deletion.md
public interface ILearningGoalDeletion
{
    // False when the user has no such goal. A second call changes nothing, the first choice on the cards stays.
    Task<bool> DeleteAsync(string ownerId, Guid learningGoalId, bool? deleteOwnCards, CancellationToken cancellationToken);

    // Again from what is known of an earlier deletion, also without the goal.
    Task RepeatAsync(string ownerId, Guid learningGoalId, DateTime deletedAt, bool deleteOwnCards, CancellationToken cancellationToken);
}