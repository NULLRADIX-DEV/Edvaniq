using Edvaniq.BuildingBlocks.Infrastructure;
using Edvaniq.Services.Planning.Application;
using Edvaniq.Services.Planning.Domain;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Edvaniq.Services.Planning.Infrastructure;

// A repeat has no user logged in, so every query names the owner.
internal sealed class LearningGoalDeletion(PlanningDbContext db, GoalChanges changes, TimeProvider time, ILogger<LearningGoalDeletion> logger)
    : ILearningGoalDeletion
{
    public Task<bool> DeleteAsync(string ownerId, Guid learningGoalId, bool? deleteOwnCards, CancellationToken cancellationToken) =>
        changes.RetryAsync(async () =>
        {
            var goal = await db.LearningGoals.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
                .FirstOrDefaultAsync(item => item.OwnerId == ownerId && item.Id == learningGoalId && item.Name != null, cancellationToken);
            if (goal is null)
            {
                return await db.DeletedLearningGoals.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
                    .AnyAsync(item => item.OwnerId == ownerId && item.LearningGoalId == learningGoalId, cancellationToken);
            }

            await RemoveAsync(goal, DeletedLearningGoal.Of(ownerId, learningGoalId, Now(), deleteOwnCards), cancellationToken);
            return true;
        });

    public Task RepeatAsync(string ownerId, Guid learningGoalId, DateTime deletedAt, bool deleteOwnCards, CancellationToken cancellationToken) =>
        changes.RetryAsync(async () =>
        {
            var goal = await db.LearningGoals.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
                .FirstOrDefaultAsync(item => item.OwnerId == ownerId && item.Id == learningGoalId, cancellationToken);
            await RemoveAsync(goal, DeletedLearningGoal.Of(ownerId, learningGoalId, deletedAt, deleteOwnCards), cancellationToken);
            return true;
        });

    private async Task RemoveAsync(LearningGoal? goal, DeletedLearningGoal marker, CancellationToken cancellationToken)
    {
        var (owner, id) = (marker.OwnerId, marker.LearningGoalId);
        var session = await changes.AbortSessionAsync(owner, id, cancellationToken);
        if (goal is not null)
        {
            // Its sessions and done blocks go by cascade.
            db.LearningGoals.Remove(goal);
        }

        var deleted = await db.DeletedLearningGoals.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .Where(item => item.OwnerId == owner)
            .Select(item => item.LearningGoalId)
            .ToHashSetAsync(cancellationToken);
        if (deleted.Add(id))
        {
            db.DeletedLearningGoals.Add(marker);
        }

        await MoveDefaultIdAsync(owner, deleted, cancellationToken);

        // a plan worked out in the same moment loses against this change
        var memory = await db.PlanMemories.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .FirstOrDefaultAsync(item => item.OwnerId == owner, cancellationToken);
        memory?.Forget(id);

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        await db.TopicsSnapshots.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .Where(item => item.OwnerId == owner && item.LearningGoalId == id)
            .ExecuteDeleteAsync(cancellationToken);

        await db.PlannedBlocks.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .Where(item => item.OwnerId == owner && item.LearningGoalId == id)
            .ExecuteDeleteAsync(cancellationToken);

        // Not through the tracker, a topic that just moved to another goal has to stay.
        var topics = await db.KnownTopics.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .Where(item => item.OwnerId == owner && item.LearningGoalId == id)
            .ExecuteDeleteAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        PlanningLog.LearningGoalDeleted(logger, id, topics);
        if (session is { } ended)
        {
            PlanningLog.SessionAbortedGoalDeleted(logger, ended, id);
        }
    }

    private async Task MoveDefaultIdAsync(string owner, HashSet<Guid> deleted, CancellationToken cancellationToken)
    {
        var stored = await db.DefaultGoalDeletions.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .FirstOrDefaultAsync(item => item.OwnerId == owner, cancellationToken);
        var deletions = stored ?? DefaultGoalDeletions.None(owner);
        if (deletions.MovePast(deleted) && stored is null)
        {
            db.DefaultGoalDeletions.Add(deletions);
        }
    }

    private DateTime Now() => time.GetUtcNow().UtcDateTime;
}