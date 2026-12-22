using Edvaniq.BuildingBlocks.Infrastructure;
using Edvaniq.Services.Assessment.Application;
using Edvaniq.Services.Assessment.Domain;

using Microsoft.EntityFrameworkCore;

namespace Edvaniq.Services.Assessment.Infrastructure;

// Across all users on purpose, the Api never registers it
internal sealed class Reports(AssessmentDbContext db, TimeProvider time) : IReports
{
    public async Task<IReadOnlyList<Report>> ListOpenAsync(CancellationToken cancellationToken) =>
        [.. (await Open(db).AsNoTracking()
            .OrderBy(question => question.FlaggedAt)
            .ThenBy(question => question.Id)
            .ToListAsync(cancellationToken))
            .Select(Report.Of)];

    public async Task<bool> HandleAsync(Guid questionId, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow().UtcDateTime;
        return await Open(db)
            .Where(question => question.Id == questionId)
            .ExecuteUpdateAsync(update => update.SetProperty(question => question.ReportHandledAt, now), cancellationToken) > 0;
    }

    internal static IQueryable<Question> Open(AssessmentDbContext db) =>
        db.Questions.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .Where(question => question.FlaggedAt != null && question.ReportHandledAt == null);
}