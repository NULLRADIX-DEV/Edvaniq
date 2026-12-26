using Edvaniq.Services.Content.Application;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Edvaniq.Services.Content.Infrastructure;

// Deletes the documents of the learning goals Planning lists as deleted, then confirms it
public sealed partial class DeletedLearningGoalPoll(IServiceScopeFactory scopes, TimeProvider time, ILogger<DeletedLearningGoalPoll> logger)
    : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(30);

    // A goal can show up in Planning after a later point in time was asked for
    public static readonly TimeSpan Overlap = TimeSpan.FromMinutes(5);

    private DateTime? lastAsked;

    public async Task RunOnceAsync(CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow().UtcDateTime;
        var since = lastAsked is { } last ? last - Overlap : now - DeletedLearningGoalSweep.Retention;
        var complete = true;
        foreach (var goal in await AskAsync(since, cancellationToken))
        {
            try
            {
                using var scope = scopes.CreateScope();
                var goals = scope.ServiceProvider.GetRequiredService<IDeletedLearningGoals>();
                await goals.DeleteAsync(goal.UserId, goal.Id, goal.DeleteOwnCards ?? false, cancellationToken);
                if (goal.Confirmed is false && await goals.IsSweptAsync(goal.UserId, goal.Id, cancellationToken))
                {
                    await scope.ServiceProvider.GetRequiredService<PlanningDeletedGoals>().ConfirmAsync(goal.Id, cancellationToken);
                }
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                // The others still get their turn, this one is asked for again
                complete = false;
                LogGoalFailed(exception);
            }
        }

        if (complete)
        {
            lastAsked = now;
        }
    }

    private async Task<IReadOnlyList<DeletedGoal>> AskAsync(DateTime since, CancellationToken cancellationToken)
    {
        using var scope = scopes.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<PlanningDeletedGoals>().SinceAsync(since, cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (true)
            {
                try
                {
                    await RunOnceAsync(stoppingToken);
                }
                catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
                {
                    // The type only: a message could name the address.
                    LogNotAsked(exception.GetType().Name);
                }

                await Task.Delay(Interval, time, stoppingToken);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Planning could not be asked for deleted learning goals ({Error}), trying again in 30 seconds")]
    private partial void LogNotAsked(string error);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The documents of a deleted learning goal could not be deleted or their deletion not confirmed, trying again in 30 seconds")]
    private partial void LogGoalFailed(Exception exception);
}