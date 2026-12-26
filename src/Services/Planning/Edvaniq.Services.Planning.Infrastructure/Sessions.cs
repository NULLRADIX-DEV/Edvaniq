using Edvaniq.Services.Planning.Application;
using Edvaniq.Services.Planning.Domain;

using Microsoft.EntityFrameworkCore;

using MySql.Data.MySqlClient;

namespace Edvaniq.Services.Planning.Infrastructure;

// Through the owner filter, so a user only ever sees their own sessions.
internal sealed class Sessions(PlanningDbContext db) : ISessions
{
    private const int DuplicateKey = 1062;

    // The learning goal was deleted in the same moment.
    private const int NoReferencedRow = 1452;

    private const int Deadlock = 1213;

    public Task<Session?> ActiveAsync(CancellationToken cancellationToken) =>
        db.Sessions.AsNoTracking().Include(session => session.Review).FirstOrDefaultAsync(session => session.EndedAt == null, cancellationToken);

    public Task<Session?> FindAsync(Guid id, CancellationToken cancellationToken) =>
        db.Sessions.AsNoTracking().Include(session => session.Review).FirstOrDefaultAsync(session => session.Id == id, cancellationToken);

    public Task<Session?> FindForChangeAsync(Guid id, CancellationToken cancellationToken) =>
        db.Sessions.Include(session => session.Review).FirstOrDefaultAsync(session => session.Id == id, cancellationToken);

    public Task<Session?> LastAbortedAsync(Guid blockId, CancellationToken cancellationToken) =>
        db.Sessions.AsNoTracking()
            .Include(session => session.Review)
            .Where(session => session.BlockId == blockId && session.Outcome == SessionOutcome.Aborted)
            .OrderByDescending(session => session.EndedAt)
            .ThenByDescending(session => session.Id)
            .FirstOrDefaultAsync(cancellationToken);

    public async Task<IReadOnlyList<Session>> OnBlockAsync(Guid blockId, CancellationToken cancellationToken) =>
        await db.Sessions.AsNoTracking().Where(session => session.BlockId == blockId).ToListAsync(cancellationToken);

    public Task<bool> AnyOfGoalAsync(Guid learningGoalId, CancellationToken cancellationToken) =>
        db.Sessions.AnyAsync(session => session.LearningGoalId == learningGoalId, cancellationToken);

    public async Task<IReadOnlyList<ReviewedBlock>> ReviewedOnAsync(DateOnly studyDay, Guid learningGoalId, CancellationToken cancellationToken) =>
        await db.Sessions.AsNoTracking()
            .Where(session => session.StudyDay == studyDay && session.LearningGoalId == learningGoalId
                && !session.IsBonus && session.CurrentStep > 0 && session.Review != null)
            .Select(session => new ReviewedBlock(session.BlockId, session.Review!.Minutes))
            .ToListAsync(cancellationToken);

    // LastActivityAt is a concurrency token: the later of two changes updates no row, and the tracker forgets the
    // session so the next read gets the stored one. Finishing also inserts the done block (#395): which of the two
    // statements fails first for the later finish is up to EF, the block's key counts as the same lost race.
    public async Task<bool> TrySaveAsync(CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateException exception)
            when (exception is DbUpdateConcurrencyException || exception.InnerException is MySqlException { Number: DuplicateKey or NoReferencedRow or Deadlock })
        {
            db.ChangeTracker.Clear();
            return false;
        }
    }

    public async Task<bool> TryAddAsync(Session session, CancellationToken cancellationToken)
    {
        db.Sessions.Add(session);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateException exception) when (exception.InnerException is MySqlException { Number: DuplicateKey or NoReferencedRow or Deadlock })
        {
            // The unique index on ActiveOwnerId: another start of the user was first.
            if (session.Review is { } review)
            {
                db.Entry(review).State = EntityState.Detached;
            }

            db.Entry(session).State = EntityState.Detached;
            return false;
        }
    }
}