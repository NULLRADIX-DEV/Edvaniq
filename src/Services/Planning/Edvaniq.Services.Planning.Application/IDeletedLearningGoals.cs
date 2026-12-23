using Edvaniq.Services.Planning.Domain;

namespace Edvaniq.Services.Planning.Application;

// The deleted learning goals of all users, only for Content and Knowledge
public interface IDeletedLearningGoals
{
    // Deleted at since or later, oldest first.
    Task<IReadOnlyList<DeletedLearningGoal>> SinceAsync(DateTime since, CancellationToken cancellationToken);
}