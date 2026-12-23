using Edvaniq.BuildingBlocks.Infrastructure;
using Edvaniq.Services.Planning.Domain;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Edvaniq.Services.Planning.Infrastructure;

// Forgets a deleted learning goal once it is long confirmed, raises the alarm if it never is
public sealed partial class DeletedLearningGoalRetention(
    IServiceScopeFactory scopes, TimeProvider time, ILogger<DeletedLearningGoalRetention> logger) : BackgroundService
{
    public static readonly TimeSpan Retention = TimeSpan.FromDays(30);

    // Deletions repeated after a restore look overdue at once, the services need some minutes to confirm.
    private static readonly TimeSpan FirstRunDelay = TimeSpan.FromMinutes(10);

    private static readonly TimeSpan Interval = TimeSpan.FromHours(1);

    // Returns how many it forgot. Sync on purpose, MySql.Data's OpenAsync can hang.
    public int RunOnce()
    {
        var now = time.GetUtcNow().UtcDateTime;
        var (cutoff, overdue) = (now - Retention, now - DeletedLearningGoal.OverdueAfter);
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PlanningDbContext>();
        var goals = db.DeletedLearningGoals.IgnoreQueryFilters([ServiceDbContext.OwnerFilter]);
        if (goals.Count(goal => goal.DeletedAt <= overdue && (goal.ContentConfirmedAt == null || goal.KnowledgeConfirmedAt == null)) is > 0 and var open)
        {
            LogOverdue(open);
        }

        return goals.Where(goal => goal.ContentConfirmedAt < cutoff && goal.KnowledgeConfirmedAt < cutoff).ExecuteDelete()
            + db.OwnerlessGoalDeletions.Where(goal => goal.DeletedAt < cutoff).ExecuteDelete();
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
                    if (RunOnce() is > 0 and var goals)
                    {
                        LogForgotten(goals);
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

    // The server's watch reads the count from the end of the line.
    [LoggerMessage(EventId = 124300, EventName = "LearningGoalDeletionsOverdue", Level = LogLevel.Error, Message = "Learning goal deletions not confirmed within 24 hours: {Count}")]
    private partial void LogOverdue(int count);

    [LoggerMessage(Level = LogLevel.Information, Message = "Forgot {Goals} learning goals whose deletion is long done")]
    private partial void LogForgotten(int goals);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Forgetting old deleted learning goals failed, trying again in an hour")]
    private partial void LogFailed(Exception exception);
}