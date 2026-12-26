namespace Edvaniq.Services.Knowledge.Application;

// Planning's deleted learning goals. Nobody is logged in here, so every query names the owner.
public interface IDeletedLearningGoals
{
    // Ask after ITopicState.TouchAsync: a deletion that commits later then makes the save lose.
    Task<bool> IsDeletedAsync(string ownerId, Guid learningGoalId, CancellationToken cancellationToken);

    // Notes the goal and removes and announces its topics in one save. False if deleted before.
    // Throws MessageNotReadyException if the topics changed meanwhile, try again in a new scope.
    Task<bool> DeleteAsync(string ownerId, Guid learningGoalId, bool deleteOwnCards, CancellationToken cancellationToken);

    // True once the second look is done.
    Task<bool> IsSweptAsync(string ownerId, Guid learningGoalId, CancellationToken cancellationToken);

    // The second look at a deleted goal. Returns how many topics were still there.
    Task<int> SweepAsync(string ownerId, Guid learningGoalId, CancellationToken cancellationToken);
}