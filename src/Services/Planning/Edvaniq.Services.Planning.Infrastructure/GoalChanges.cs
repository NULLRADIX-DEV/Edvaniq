using Edvaniq.BuildingBlocks.Application;
using Edvaniq.BuildingBlocks.Infrastructure;
using Edvaniq.Services.Planning.Application;

using Microsoft.EntityFrameworkCore;

using MySql.Data.MySqlClient;

namespace Edvaniq.Services.Planning.Infrastructure;

// What deleting and completing a learning goal share
internal sealed class GoalChanges(PlanningDbContext db, IEventOutbox outbox, TimeProvider time)
{
    private const int MaxAttempts = 5;

    private const int Deadlock = 1213;

    // Tracked: a signal in the same moment makes the save fail and the change starts over.
    public async Task<Guid?> AbortSessionAsync(string owner, Guid goal, CancellationToken cancellationToken)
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
        session.Abort(time.GetUtcNow().UtcDateTime);
        outbox.Add(SessionEnds.EventOf(session, unitStartedAt));
        return session.Id;
    }

    public async Task<T> RetryAsync<T>(Func<Task<T>> change)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await change();
            }
            catch (Exception exception)
                when (attempt < MaxAttempts && exception is DbUpdateException or MySqlException { Number: Deadlock })
            {
                db.ChangeTracker.Clear();
            }
        }
    }
}