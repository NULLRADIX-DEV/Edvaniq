using Edvaniq.Services.Planning.Application;
using Edvaniq.Services.Planning.Domain;

namespace Edvaniq.Services.Planning.UnitTests;

internal sealed class FakeDeletedGoals(params (string Owner, Guid Goal)[] deleted) : IDeletedLearningGoals
{
    public Task<bool> IsDeletedAsync(string ownerId, Guid learningGoalId, CancellationToken cancellationToken) =>
        Task.FromResult(deleted.Contains((ownerId, learningGoalId)));

    public Task<IReadOnlyList<DeletedLearningGoal>> SinceAsync(DateTime since, GoalDataService service, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<bool> ConfirmAsync(Guid learningGoalId, GoalDataService service, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public IReadOnlyList<DeletedLearningGoal> List() => throw new NotSupportedException();
}