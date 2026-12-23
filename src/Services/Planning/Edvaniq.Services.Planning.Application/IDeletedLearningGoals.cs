using Edvaniq.Services.Planning.Domain;

namespace Edvaniq.Services.Planning.Application;

// The deleted learning goals of all users, for other services and consumers
public interface IDeletedLearningGoals
{
    // Deleted at since or later, oldest first.
    Task<IReadOnlyList<DeletedLearningGoal>> SinceAsync(DateTime since, CancellationToken cancellationToken);

    Task<bool> IsDeletedAsync(string ownerId, Guid learningGoalId, CancellationToken cancellationToken);
}