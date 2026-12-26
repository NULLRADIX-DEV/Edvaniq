using Edvaniq.Services.Planning.Domain;

namespace Edvaniq.Services.Planning.Application;

// Ends a learning goal of the current user after its exam, a session running on it ends too
public interface ILearningGoalCompletion
{
    // Goal is null when the user has no such goal, Completed false while its exam is not over.
    Task<(LearningGoal? Goal, bool Completed)> CompleteAsync(Guid learningGoalId, CancellationToken cancellationToken);
}