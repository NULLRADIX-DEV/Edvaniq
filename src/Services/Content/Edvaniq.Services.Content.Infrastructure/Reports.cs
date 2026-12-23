using Edvaniq.BuildingBlocks.Infrastructure;
using Edvaniq.Services.Content.Application;
using Edvaniq.Services.Content.Domain;

using Microsoft.EntityFrameworkCore;

namespace Edvaniq.Services.Content.Infrastructure;

// Across all users on purpose, the Api never registers it
internal sealed class Reports(ContentDbContext db) : IReports
{
    public async Task<IReadOnlyList<Report>> ListOpenAsync(CancellationToken cancellationToken) =>
        await Open(db)
            .OrderBy(summary => summary.FlaggedAt)
            .ThenBy(summary => summary.Id)
            .Select(summary => new Report(
                summary.Id, summary.FlaggedAt!.Value, summary.ReportReason, summary.Length, summary.Text!, summary.Model!, summary.PromptVersion!))
            .ToListAsync(cancellationToken);

    public async Task<bool> HandleAsync(Guid summaryId, CancellationToken cancellationToken)
    {
        var owner = await Open(db).Where(summary => summary.Id == summaryId).Select(summary => summary.OwnerId).FirstOrDefaultAsync(cancellationToken);
        if (owner is null)
        {
            return false;
        }

        // A kept answer would bring the reported text right back
        await db.AiAnswers.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .Where(answer => answer.OwnerId == owner && answer.Purpose == AiAttempt.Summary)
            .ExecuteDeleteAsync(cancellationToken);
        return await Open(db).Where(summary => summary.Id == summaryId).ExecuteDeleteAsync(cancellationToken) > 0;
    }

    internal static IQueryable<TopicSummary> Open(ContentDbContext db) =>
        db.TopicSummaries.IgnoreQueryFilters([ServiceDbContext.OwnerFilter]).Where(summary => summary.FlaggedAt != null);
}