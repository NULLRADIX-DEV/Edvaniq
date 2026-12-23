using Edvaniq.BuildingBlocks.Infrastructure;
using Edvaniq.Services.Content.Application;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Edvaniq.Services.Content.Infrastructure;

// Looks once more for documents of a deleted learning goal, and forgets the goal after Retention.
// Only the Api runs it, the worker can't delete files.
public sealed partial class DeletedLearningGoalSweep(IServiceScopeFactory scopes, TimeProvider time, ILogger<DeletedLearningGoalSweep> logger)
    : BackgroundService
{
    public static readonly TimeSpan SweepAfter = TimeSpan.FromMinutes(2);

    // Same as in Knowledge and Planning
    public static readonly TimeSpan Retention = TimeSpan.FromDays(30);

    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    public async Task RunOnceAsync(CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow().UtcDateTime;
        foreach (var (owner, goal) in Due(now - SweepAfter))
        {
            using var scope = scopes.CreateScope();
            var documents = await scope.ServiceProvider.GetRequiredService<IDeletedLearningGoals>().SweepAsync(owner, goal, cancellationToken);
            if (documents > 0)
            {
                LogLeftovers(documents);
            }
        }

        Forget(now - Retention);
    }

    // Sync on purpose, MySql.Data's OpenAsync can hang
    private List<(string Owner, Guid Goal)> Due(DateTime until)
    {
        using var scope = scopes.CreateScope();
        return [.. scope.ServiceProvider.GetRequiredService<ContentDbContext>().DeletedLearningGoals
            .IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .Where(goal => !goal.Swept && goal.DeletedAt <= until)
            .Select(goal => new { goal.OwnerId, goal.LearningGoalId })
            .AsEnumerable()
            .Select(goal => (goal.OwnerId, goal.LearningGoalId))];
    }

    private void Forget(DateTime until)
    {
        using var scope = scopes.CreateScope();
        scope.ServiceProvider.GetRequiredService<ContentDbContext>().DeletedLearningGoals
            .IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .Where(goal => goal.Swept && goal.DeletedAt <= until)
            .ExecuteDelete();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (true)
            {
                await Task.Delay(Interval, time, stoppingToken);
                try
                {
                    await RunOnceAsync(stoppingToken);
                }
                catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
                {
                    LogFailed(exception);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Sweep removed {Documents} documents left in a deleted learning goal")]
    private partial void LogLeftovers(int documents);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Sweep for documents of deleted learning goals failed, trying again in a minute")]
    private partial void LogFailed(Exception exception);
}