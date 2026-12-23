using Edvaniq.Services.Assessment.Application;
using Edvaniq.Services.Assessment.Domain;

using Microsoft.EntityFrameworkCore;

namespace Edvaniq.Services.Assessment.Infrastructure;

// No query here mentions the owner: the filter of ServiceDbContext adds it to every one of them.
internal sealed class FlaggedQuestions(AssessmentDbContext db) : IFlaggedQuestions
{
    public Task<Question?> FindAsync(Guid id, CancellationToken cancellationToken) =>
        db.Questions.FirstOrDefaultAsync(question => question.Id == id, cancellationToken);

    public Task<DateTime?> LastReleaseAsync(Guid id, CancellationToken cancellationToken) =>
        db.ReportDecisions
            .Where(decision => decision.ItemId == id && decision.Verdict == ReportVerdict.Released)
            .MaxAsync(decision => (DateTime?)decision.DecidedAt, cancellationToken);

    // FlaggedAt is a concurrency token, the losing flag rolls back with its outbox row
    public async Task<bool> SaveAsync(CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateConcurrencyException)
        {
            db.ChangeTracker.Clear();
            return false;
        }
    }
}