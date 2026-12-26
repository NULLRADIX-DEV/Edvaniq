using Edvaniq.Services.Planning.Domain;

namespace Edvaniq.Services.Planning.Application;

// The deleted learning goals of all users, for other services and consumers
public interface IDeletedLearningGoals
{
    // One answer names at most this many
    const int MaxListed = 500;

    // What the service has not confirmed, however old, then the rest since then. Both oldest first.
    Task<IReadOnlyList<DeletedLearningGoal>> SinceAsync(DateTime since, GoalDataService service, CancellationToken cancellationToken);

    // False if no such goal was deleted, or it's long done.
    Task<bool> ConfirmAsync(Guid learningGoalId, GoalDataService service, CancellationToken cancellationToken);

    // Oldest first. Sync on purpose, MySql.Data's OpenAsync can hang.
    IReadOnlyList<DeletedLearningGoal> List();

    Task<bool> IsDeletedAsync(string ownerId, Guid learningGoalId, CancellationToken cancellationToken);
}