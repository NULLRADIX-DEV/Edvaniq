using Edvaniq.BuildingBlocks.Infrastructure;
using Edvaniq.Services.Planning.Application;
using Edvaniq.Services.Planning.Domain;

using Microsoft.EntityFrameworkCore;

namespace Edvaniq.Services.Planning.Infrastructure;

internal sealed class DeletedLearningGoals(PlanningDbContext db) : IDeletedLearningGoals
{
    // Past the owner filter on purpose, the callers are services
    public async Task<IReadOnlyList<DeletedLearningGoal>> SinceAsync(DateTime since, CancellationToken cancellationToken) =>
        await db.DeletedLearningGoals.IgnoreQueryFilters([ServiceDbContext.OwnerFilter]).AsNoTracking()
            .Where(goal => goal.DeletedAt >= since)
            .OrderBy(goal => goal.DeletedAt)
            .ThenBy(goal => goal.LearningGoalId)
            .ToListAsync(cancellationToken);

    public async Task<bool> IsDeletedAsync(string ownerId, Guid learningGoalId, CancellationToken cancellationToken) =>
        await db.DeletedLearningGoals.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .AnyAsync(goal => goal.OwnerId == ownerId && goal.LearningGoalId == learningGoalId, cancellationToken)
        || await db.OwnerlessGoalDeletions.AnyAsync(goal => goal.LearningGoalId == learningGoalId, cancellationToken);
}