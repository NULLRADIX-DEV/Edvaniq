using Edvaniq.BuildingBlocks.Application;
using Edvaniq.BuildingBlocks.Infrastructure;
using Edvaniq.Services.Planning.Application;
using Edvaniq.Services.Planning.Domain;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

using MySql.Data.MySqlClient;

namespace Edvaniq.Services.Planning.Infrastructure;

// A repeat has no user logged in, so every query names the owner.
internal sealed class LearningGoalDeletion(PlanningDbContext db, IEventOutbox outbox, TimeProvider time, ILogger<LearningGoalDeletion> logger)
    : ILearningGoalDeletion
{
    private const int MaxAttempts = 5;

    private const int Deadlock = 1213;

    public Task<bool> DeleteAsync(string ownerId, Guid learningGoalId, bool? deleteOwnCards, CancellationToken cancellationToken) =>
        TryAsync(async () =>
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
        TryAsync(async () =>
        {
            var goal = await db.LearningGoals.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
                .FirstOrDefaultAsync(item => item.OwnerId == ownerId && item.Id == learningGoalId, cancellationToken);
            await RemoveAsync(goal, DeletedLearningGoal.Of(ownerId, learningGoalId, deletedAt, deleteOwnCards), cancellationToken);
            return true;
        });

    private async Task RemoveAsync(LearningGoal? goal, DeletedLearningGoal marker, CancellationToken cancellationToken)
    {
        var (owner, id) = (marker.OwnerId, marker.LearningGoalId);
        var session = await EndSessionAsync(owner, id, cancellationToken);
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

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        await db.TopicsSnapshots.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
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

    // Tracked: a signal in the same moment makes the save fail and the deletion starts over.
    private async Task<Guid?> EndSessionAsync(string owner, Guid goal, CancellationToken cancellationToken)
    {
        var session = await db.Sessions.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .FirstOrDefaultAsync(item => item.OwnerId == owner && item.LearningGoalId == goal && item.EndedAt == null, cancellationToken);
        if (session is null)
        {
            return null;
        }

        var onBlock = await db.Sessions.IgnoreQueryFilters([ServiceDbContext.OwnerFilter]).AsNoTracking()
            .Where(item => item.OwnerId == owner && item.BlockId == session.BlockId)
            .ToListAsync(cancellationToken);
        var unitStartedAt = session.UnitStartedAt(onBlock);
        session.Abort(Now());
        outbox.Add(SessionEnds.EventOf(session, unitStartedAt));
        return session.Id;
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

    private async Task<bool> TryAsync(Func<Task<bool>> delete)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await delete();
            }
            catch (Exception exception)
                when (attempt < MaxAttempts && exception is DbUpdateException or MySqlException { Number: Deadlock })
            {
                db.ChangeTracker.Clear();
            }
        }
    }

    private DateTime Now() => time.GetUtcNow().UtcDateTime;
}