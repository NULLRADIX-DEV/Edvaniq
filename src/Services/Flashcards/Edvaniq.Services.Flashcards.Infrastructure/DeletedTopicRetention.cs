using Edvaniq.BuildingBlocks.Infrastructure;
using Edvaniq.Services.Flashcards.Domain;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Edvaniq.Services.Flashcards.Infrastructure;

// Forgets deleted topics once no event about them can arrive anymore.
public sealed partial class DeletedTopicRetention(IServiceScopeFactory scopes, TimeProvider time, ILogger<DeletedTopicRetention> logger)
    : BackgroundService
{
    private static readonly TimeSpan FirstRunDelay = TimeSpan.FromMinutes(1);

    private static readonly TimeSpan Interval = TimeSpan.FromHours(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(FirstRunDelay, time, stoppingToken);
            while (true)
            {
                try
                {
                    LogDeleted(RunOnce());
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

    // Synchronous, MySql.Data's OpenAsync can hang forever.
    public int RunOnce()
    {
        var cutoff = time.GetUtcNow().UtcDateTime.AddDays(-DeletedTopic.RetentionDays);
        using var scope = scopes.CreateScope();
        return scope.ServiceProvider.GetRequiredService<FlashcardsDbContext>().DeletedTopics
            .IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .Where(topic => topic.DeletedAt < cutoff)
            .ExecuteDelete();
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Retention forgot {Topics} deleted topics")]
    private partial void LogDeleted(int topics);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Retention of deleted topics failed")]
    private partial void LogFailed(Exception exception);
}