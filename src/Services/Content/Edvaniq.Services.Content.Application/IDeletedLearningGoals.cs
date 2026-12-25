namespace Edvaniq.Services.Content.Application;

// Planning's deleted learning goals. Nobody is logged in here, so every query names the owner.
public interface IDeletedLearningGoals
{
    // Marks the goal, then deletes its data. After a failure the next call goes on from there.
    Task DeleteAsync(string ownerId, Guid learningGoalId, bool deleteOwnCards, CancellationToken cancellationToken);

    // True once the second look is done.
    Task<bool> IsSweptAsync(string ownerId, Guid learningGoalId, CancellationToken cancellationToken);

    // The second look at a deleted goal. Returns how many documents were still there.
    Task<int> SweepAsync(string ownerId, Guid learningGoalId, CancellationToken cancellationToken);
}