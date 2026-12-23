using Edvaniq.BuildingBlocks.Infrastructure;
using Edvaniq.Services.LearningEngine.Application;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Edvaniq.Services.LearningEngine.Infrastructure;

// An event handled during the deletion can still save after it, this looks a second time
public sealed partial class DeletedTopicSweep(IServiceScopeFactory scopes, TimeProvider time, ILogger<DeletedTopicSweep> logger)
    : BackgroundService
{
    public static readonly TimeSpan SweepAfter = TimeSpan.FromMinutes(2);

    // Longer than any event can come late, like DeletedUserRetention
    public static readonly TimeSpan Retention = TimeSpan.FromDays(30);

    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    public async Task RunOnceAsync(CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow().UtcDateTime;
        foreach (var owner in OwnersDue(now - SweepAfter))
        {
            await SweepAsync(owner, now - SweepAfter, cancellationToken);
        }

        Forget(now - Retention);
    }

    // Sync on purpose, MySql.Data's OpenAsync can hang
    private List<string> OwnersDue(DateTime until)
    {
        using var scope = scopes.CreateScope();
        return [.. scope.ServiceProvider.GetRequiredService<LearningEngineDbContext>().DeletedTopics
            .IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .Where(topic => !topic.Swept && topic.DeletedAt <= until)
            .Select(topic => topic.OwnerId)
            .Distinct()];
    }

    private async Task SweepAsync(string owner, DateTime until, CancellationToken cancellationToken)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<LearningEngineDbContext>();
        var due = db.DeletedTopics.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .Where(topic => topic.OwnerId == owner && !topic.Swept && topic.DeletedAt <= until)
            .ToList();
        var rows = await scope.ServiceProvider.GetRequiredService<IDeletedTopics>()
            .RemoveAsync(owner, [.. due.Select(topic => topic.TopicId)], cancellationToken);
        foreach (var topic in due)
        {
            topic.MarkSwept();
        }

        db.SaveChanges();
        if (rows > 0)
        {
            LogLeftovers(rows);
        }
    }

    private void Forget(DateTime until)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<LearningEngineDbContext>();
        db.DeletedTopics.RemoveRange(db.DeletedTopics.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .Where(topic => topic.Swept && topic.DeletedAt <= until));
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

    [LoggerMessage(Level = LogLevel.Information, Message = "Sweep removed {Rows} rows deleted topics got after their deletion")]
    private partial void LogLeftovers(int rows);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Sweep for rows of deleted topics failed, trying again in a minute")]
    private partial void LogFailed(Exception exception);
}