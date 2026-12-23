using Edvaniq.BuildingBlocks.Infrastructure;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Edvaniq.Services.Planning.Infrastructure;

// Forgets a deleted learning goal once Content and Knowledge had Retention to ask for it
public sealed partial class DeletedLearningGoalRetention(
    IServiceScopeFactory scopes, TimeProvider time, ILogger<DeletedLearningGoalRetention> logger) : BackgroundService
{
    public static readonly TimeSpan Retention = TimeSpan.FromDays(30);

    private static readonly TimeSpan FirstRunDelay = TimeSpan.FromMinutes(1);

    private static readonly TimeSpan Interval = TimeSpan.FromHours(1);

    // Returns how many it forgot. Sync on purpose, MySql.Data's OpenAsync can hang.
    public int RunOnce()
    {
        var cutoff = time.GetUtcNow().UtcDateTime - Retention;
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PlanningDbContext>();
        return db.DeletedLearningGoals.IgnoreQueryFilters([ServiceDbContext.OwnerFilter]).Where(goal => goal.DeletedAt < cutoff).ExecuteDelete()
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

    [LoggerMessage(Level = LogLevel.Information, Message = "Forgot {Goals} learning goals whose deletion is long done")]
    private partial void LogForgotten(int goals);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Forgetting old deleted learning goals failed, trying again in an hour")]
    private partial void LogFailed(Exception exception);
}