using Edvaniq.BuildingBlocks.Application;
using Edvaniq.Services.Planning.Application;
using Edvaniq.Services.Planning.Domain;

using Microsoft.EntityFrameworkCore;

using MySql.Data.MySqlClient;

namespace Edvaniq.Services.Planning.Infrastructure;

// The default goal has the same key for every request of a user (LearningGoal.DefaultIdFor). Two first requests at once
// both insert it, the database lets one through, and the other finds the goal on its second look.
internal sealed class LearningGoals(PlanningDbContext db, ICurrentUser currentUser, ILearningGoalDeletion deletion, TimeProvider time)
    : ILearningGoals
{
    private const int DuplicateKey = 1062;
    private const int Deadlock = 1213;
    private const int DeadlockRetries = 2;

    // Twice for two calls at once, once more for a deletion in between.
    private const int Attempts = 3;

    public async Task<Guid> DefaultIdAsync(CancellationToken cancellationToken) =>
        LearningGoal.DefaultIdFor(currentUser.Id, await DeletionsAsync(cancellationToken));

    public async Task<LearningGoal> DefaultAsync(CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < Attempts; attempt++)
        {
            var goal = LearningGoal.CreateDefault(currentUser.Id, time.GetUtcNow().UtcDateTime, await DeletionsAsync(cancellationToken));
            if (await FindAnyAsync(goal.Id, cancellationToken) is { } stored)
            {
                return stored;
            }

            // Losing the insert is fine, the goal of the call that won is the same one.
            await TryInsertAsync(goal, cancellationToken);
        }

        return await FindAnyAsync(await DefaultIdAsync(cancellationToken), cancellationToken)
            ?? throw new InvalidOperationException("The default learning goal was not stored.");
    }

    public async Task<LearningGoal> CreateAsync(LearningGoalFields fields, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow().UtcDateTime;

        // Losing the insert of the default goal to DefaultAsync leaves a default goal to take over.
        for (var attempt = 0; attempt < Attempts; attempt++)
        {
            var defaultId = await DefaultIdAsync(cancellationToken);

            // One statement, so of calls at the same time only one finds the name still empty.
            var taken = await db.LearningGoals
                .Where(goal => goal.Id == defaultId && goal.Name == null)
                .ExecuteUpdateAsync(
                    goal => goal
                        .SetProperty(stored => stored.CreatedAt, now)
                        .SetProperty(stored => stored.Kind, fields.Kind)
                        .SetProperty(stored => stored.Name, fields.Name)
                        .SetProperty(stored => stored.ExamType, fields.ExamType)
                        .SetProperty(stored => stored.ExamDate, fields.ExamDate)
                        .SetProperty(stored => stored.Level, fields.Level)
                        .SetProperty(stored => stored.OutputLanguage, fields.OutputLanguage)
                        .SetProperty(stored => stored.Goal, fields.Goal),
                    cancellationToken);
            if (taken == 1)
            {
                return await StoredAsync(defaultId, cancellationToken);
            }

            if (await db.LearningGoals.AnyAsync(goal => goal.Id == defaultId, cancellationToken))
            {
                break;
            }

            if (await TryInsertAsync(LearningGoal.Create(defaultId, currentUser.Id, fields, now), cancellationToken))
            {
                return await StoredAsync(defaultId, cancellationToken);
            }
        }

        var goal = LearningGoal.Create(Guid.CreateVersion7(time.GetUtcNow()), currentUser.Id, fields, now);
        for (var retries = 0; ; retries++)
        {
            db.LearningGoals.Add(goal);
            try
            {
                await db.SaveChangesAsync(cancellationToken);
                return await StoredAsync(goal.Id, cancellationToken);
            }
            catch (DbUpdateException exception) when (
                exception.InnerException is MySqlException { Number: Deadlock } && retries < DeadlockRetries)
            {
                // MySQL rolled the whole save back
                db.ChangeTracker.Clear();
            }
        }
    }

    public async Task<IReadOnlyList<LearningGoal>> ListAsync(CancellationToken cancellationToken) =>
        await db.LearningGoals.AsNoTracking()
            .Where(goal => goal.Name != null)
            .OrderBy(goal => goal.CreatedAt)
            .ThenBy(goal => goal.Id)
            .ToListAsync(cancellationToken);

    public Task<LearningGoal?> FindAsync(Guid id, CancellationToken cancellationToken) =>
        db.LearningGoals.AsNoTracking().FirstOrDefaultAsync(goal => goal.Id == id && goal.Name != null, cancellationToken);

    public Task<LearningGoal?> FindForChangeAsync(Guid id, CancellationToken cancellationToken) =>
        db.LearningGoals.FirstOrDefaultAsync(goal => goal.Id == id && goal.Name != null, cancellationToken);

    public async Task<bool> TrySaveAsync(CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateConcurrencyException)
        {
            return false;
        }
    }

    public Task<LearningGoal?> FindWithDefaultAsync(Guid id, CancellationToken cancellationToken) =>
        db.LearningGoals.AsNoTracking().FirstOrDefaultAsync(goal => goal.Id == id, cancellationToken);

    // Only for the default id, stores nothing once a deletion moved it on.
    private async Task<bool> TryInsertAsync(LearningGoal goal, CancellationToken cancellationToken)
    {
        db.LearningGoals.Add(goal);
        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
            if (!await db.DeletedLearningGoals.AnyAsync(deleted => deleted.LearningGoalId == goal.Id, cancellationToken))
            {
                await transaction.CommitAsync(cancellationToken);
                return true;
            }

            await transaction.RollbackAsync(cancellationToken);
            db.ChangeTracker.Clear();
            return false;
        }
        catch (DbUpdateException exception) when (exception.InnerException is MySqlException { Number: DuplicateKey or Deadlock })
        {
            // The rejected goal would stay in the tracker and come back instead of the stored one.
            db.ChangeTracker.Clear();
            return false;
        }
    }

    // After a restore the count can be too old, repeating the deletion moves it on.
    private async Task<int> DeletionsAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            var count = await db.DefaultGoalDeletions.Select(deletions => deletions.Count).FirstOrDefaultAsync(cancellationToken);
            var id = LearningGoal.DefaultIdFor(currentUser.Id, count);
            if (await db.OwnerlessGoalDeletions.AsNoTracking().FirstOrDefaultAsync(goal => goal.LearningGoalId == id, cancellationToken) is not { } deleted)
            {
                return count;
            }

            await deletion.RepeatAsync(currentUser.Id, id, deleted.DeletedAt, deleted.DeleteOwnCards, cancellationToken);
        }
    }

    private async Task<LearningGoal> StoredAsync(Guid id, CancellationToken cancellationToken) =>
        await FindAnyAsync(id, cancellationToken) ?? throw new InvalidOperationException("The learning goal was not stored.");

    private Task<LearningGoal?> FindAnyAsync(Guid id, CancellationToken cancellationToken) =>
        db.LearningGoals.AsNoTracking().FirstOrDefaultAsync(goal => goal.Id == id, cancellationToken);
}