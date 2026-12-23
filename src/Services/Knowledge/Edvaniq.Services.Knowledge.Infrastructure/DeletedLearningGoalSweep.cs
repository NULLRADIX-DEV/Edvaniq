using Edvaniq.BuildingBlocks.Infrastructure;
using Edvaniq.Services.Knowledge.Application;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Edvaniq.Services.Knowledge.Infrastructure;

// Looks once more for topics of a deleted learning goal, and forgets the goal after Retention
public sealed partial class DeletedLearningGoalSweep(IServiceScopeFactory scopes, TimeProvider time, ILogger<DeletedLearningGoalSweep> logger)
    : BackgroundService
{
    public static readonly TimeSpan SweepAfter = TimeSpan.FromMinutes(2);

    // Longer than any event can come late, like DeletedUserRetention
    public static readonly TimeSpan Retention = TimeSpan.FromDays(30);

    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    public async Task RunOnceAsync(CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow().UtcDateTime;
        foreach (var (owner, goal) in Due(now - SweepAfter))
        {
            using var scope = scopes.CreateScope();
            var topics = await scope.ServiceProvider.GetRequiredService<IDeletedLearningGoals>().SweepAsync(owner, goal, cancellationToken);
            if (topics > 0)
            {
                LogLeftovers(topics);
            }
        }

        Forget(now - Retention);
    }

    // Sync on purpose, MySql.Data's OpenAsync can hang
    private List<(string Owner, Guid Goal)> Due(DateTime until)
    {
        using var scope = scopes.CreateScope();
        return [.. scope.ServiceProvider.GetRequiredService<KnowledgeDbContext>().DeletedLearningGoals
            .IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .Where(goal => !goal.Swept && goal.DeletedAt <= until)
            .Select(goal => new { goal.OwnerId, goal.LearningGoalId })
            .AsEnumerable()
            .Select(goal => (goal.OwnerId, goal.LearningGoalId))];
    }

    private void Forget(DateTime until)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<KnowledgeDbContext>();
        var expired = db.DeletedLearningGoals.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .Where(goal => goal.Swept && goal.DeletedAt <= until)
            .ToList();
        foreach (var goal in expired)
        {
            db.TopicSets.RemoveRange(db.TopicSets.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
                .Where(set => set.OwnerId == goal.OwnerId && set.LearningGoalId == goal.LearningGoalId));
        }

        db.DeletedLearningGoals.RemoveRange(expired);
        db.SaveChanges();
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

    [LoggerMessage(Level = LogLevel.Information, Message = "Sweep removed {Topics} topics a deleted learning goal got after its deletion")]
    private partial void LogLeftovers(int topics);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Sweep for topics of deleted learning goals failed, trying again in a minute")]
    private partial void LogFailed(Exception exception);
}