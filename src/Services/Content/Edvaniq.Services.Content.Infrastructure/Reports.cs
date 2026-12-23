using Edvaniq.BuildingBlocks.Infrastructure;
using Edvaniq.Services.Content.Application;
using Edvaniq.Services.Content.Domain;

using Microsoft.EntityFrameworkCore;

namespace Edvaniq.Services.Content.Infrastructure;

// Across all users on purpose, the Api never registers it
internal sealed class Reports(ContentDbContext db, TimeProvider time) : IReports
{
    public async Task<IReadOnlyList<Report>> ListOpenAsync(CancellationToken cancellationToken) =>
        await Open(db)
            .OrderBy(summary => summary.FlaggedAt)
            .ThenBy(summary => summary.Id)
            .Select(summary => new Report(
                summary.Id, summary.FlaggedAt!.Value, summary.ReportReason, summary.Length, summary.Text!, summary.Model!, summary.PromptVersion!))
            .ToListAsync(cancellationToken);

    public Task<bool> ReleaseAsync(Guid summaryId, CancellationToken cancellationToken) =>
        DecideAsync(summaryId, ReportVerdict.Released, (summary, _) => summary.ExecuteUpdateAsync(
            update => update.SetProperty(item => item.FlaggedAt, (DateTime?)null).SetProperty(item => item.ReportReason, (ReportReason?)null),
            cancellationToken), cancellationToken);

    public Task<bool> DeleteAsync(Guid summaryId, CancellationToken cancellationToken) =>
        DecideAsync(summaryId, ReportVerdict.Deleted, async (summary, owner) =>
        {
            // A kept answer would bring the reported text right back
            await db.AiAnswers.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
                .Where(answer => answer.OwnerId == owner && answer.Purpose == AiAttempt.Summary)
                .ExecuteDeleteAsync(cancellationToken);
            return await summary.ExecuteDeleteAsync(cancellationToken);
        }, cancellationToken);

    internal static IQueryable<TopicSummary> Open(ContentDbContext db) =>
        db.TopicSummaries.IgnoreQueryFilters([ServiceDbContext.OwnerFilter]).Where(summary => summary.FlaggedAt != null);

    // One transaction, so of two decisions at once only the first one counts and is kept
    private async Task<bool> DecideAsync(
        Guid summaryId, ReportVerdict verdict, Func<IQueryable<TopicSummary>, string, Task<int>> apply, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var summary = Open(db).Where(summary => summary.Id == summaryId);
        var report = await summary
            .Select(item => new { item.OwnerId, item.ReportReason, FlaggedAt = item.FlaggedAt!.Value })
            .FirstOrDefaultAsync(cancellationToken);
        if (report is null || await apply(summary, report.OwnerId) == 0)
        {
            return false;
        }

        db.ReportDecisions.Add(ReportDecision.Of(
            report.OwnerId, summaryId, verdict, report.ReportReason, report.FlaggedAt, time.GetUtcNow().UtcDateTime));
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }
}