using Edvaniq.BuildingBlocks.Infrastructure;
using Edvaniq.Services.Planning.Domain;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Edvaniq.Services.Planning.Infrastructure;

// Deletes ended sessions and done blocks after a year and the plan of past days after two weeks
public sealed partial class SessionRetention(
    IServiceScopeFactory scopes, TimeProvider time, ILogger<SessionRetention> logger) : BackgroundService
{
    public const int Months = 12;

    public const int PlannedDays = 14;

    public const int DefaultBatchSize = 500;

    private static readonly TimeSpan FirstRunDelay = TimeSpan.FromMinutes(1);

    private static readonly TimeSpan Interval = TimeSpan.FromHours(1);

    // Sync on purpose, MySql.Data's OpenAsync can hang.
    public (int Sessions, int Blocks, int Planned) RunOnce(CancellationToken cancellationToken, int batchSize = DefaultBatchSize)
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
        var firstDay = TodayPlanner.TodayOf(time.GetUtcNow().UtcDateTime).AddDays(-PlannedDays);
        var planned = InBatches(
            db =>
            {
                var old = db.PlannedBlocks.IgnoreQueryFilters([ServiceDbContext.OwnerFilter]);
                var ids = old.Where(block => block.StudyDay < firstDay)
                    .OrderBy(block => block.StudyDay)
                    .Select(block => block.Id)
                    .Take(batchSize)
                    .ToList();
                return ids.Count == 0 ? 0 : old.Where(block => ids.Contains(block.Id)).ExecuteDelete();
            },
            cancellationToken);
        InBatches(
            db =>
            {
                var memories = db.PlanMemories.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
                    .Where(memory => memory.OldestDay < firstDay)
                    .OrderBy(memory => memory.OldestDay)
                    .Take(batchSize)
                    .ToList();
                memories.ForEach(memory => memory.ForgetBefore(firstDay));
                try
                {
                    db.SaveChanges();
                }
                catch (DbUpdateConcurrencyException)
                {
                    // someone came back just now, the next batch reads again
                }

                return memories.Count;
            },
            cancellationToken);
        return (sessions, blocks, planned);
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
                    var (sessions, blocks, planned) = RunOnce(stoppingToken);
                    if (sessions + blocks + planned > 0)
                    {
                        LogDeleted(sessions, blocks, planned);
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

    [LoggerMessage(Level = LogLevel.Information, Message = "Deleted {Sessions} old sessions, {Blocks} old done blocks and {Planned} old planned blocks")]
    private partial void LogDeleted(int sessions, int blocks, int planned);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Deleting old sessions, blocks and plans failed, trying again in an hour")]
    private partial void LogFailed(Exception exception);
}