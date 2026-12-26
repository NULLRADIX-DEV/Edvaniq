using Edvaniq.BuildingBlocks.Infrastructure;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Edvaniq.Services.Planning.Infrastructure;

// Deletes ended sessions and done blocks after a year, the plan never looks back that far
public sealed partial class SessionRetention(
    IServiceScopeFactory scopes, TimeProvider time, ILogger<SessionRetention> logger) : BackgroundService
{
    public const int Months = 12;

    public const int DefaultBatchSize = 500;

    private static readonly TimeSpan FirstRunDelay = TimeSpan.FromMinutes(1);

    private static readonly TimeSpan Interval = TimeSpan.FromHours(1);

    // Sync on purpose, MySql.Data's OpenAsync can hang.
    public (int Sessions, int Blocks) RunOnce(CancellationToken cancellationToken, int batchSize = DefaultBatchSize)
    {
        var cutoff = time.GetUtcNow().UtcDateTime.AddMonths(-Months);
        var sessions = InBatches(
            db =>
            {
                // A running session has no end, its age doesn't matter
                var ended = db.Sessions.IgnoreQueryFilters([ServiceDbContext.OwnerFilter]);
                var ids = ended.Where(session => session.EndedAt < cutoff)
                    .OrderBy(session => session.EndedAt)
                    .Select(session => session.Id)
                    .Take(batchSize)
                    .ToList();
                return ids.Count == 0 ? 0 : ended.Where(session => ids.Contains(session.Id)).ExecuteDelete();
            },
            cancellationToken);
        var blocks = InBatches(
            db =>
            {
                var done = db.DoneBlocks.IgnoreQueryFilters([ServiceDbContext.OwnerFilter]);
                var ids = done.Where(block => block.DoneAt < cutoff)
                    .OrderBy(block => block.DoneAt)
                    .Select(block => block.Id)
                    .Take(batchSize)
                    .ToList();
                return ids.Count == 0 ? 0 : done.Where(block => ids.Contains(block.Id)).ExecuteDelete();
            },
            cancellationToken);
        return (sessions, blocks);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(FirstRunDelay, time, stoppingToken);
            while (true)
            {
                try
                {
                    var (sessions, blocks) = RunOnce(stoppingToken);
                    if (sessions + blocks > 0)
                    {
                        LogDeleted(sessions, blocks);
                    }
                }
                catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
                {
                    LogFailed(exception);
                }

                await Task.Delay(Interval, time, stoppingToken);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private int InBatches(Func<PlanningDbContext, int> delete, CancellationToken cancellationToken)
    {
        var total = 0;
        while (!cancellationToken.IsCancellationRequested)
        {
            using var scope = scopes.CreateScope();
            var deleted = delete(scope.ServiceProvider.GetRequiredService<PlanningDbContext>());
            if (deleted == 0)
            {
                break;
            }

            total += deleted;
        }

        return total;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Deleted {Sessions} old sessions and {Blocks} old done blocks")]
    private partial void LogDeleted(int sessions, int blocks);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Deleting old sessions and done blocks failed, trying again in an hour")]
    private partial void LogFailed(Exception exception);
}