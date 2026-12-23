using Edvaniq.BuildingBlocks.Infrastructure;
using Edvaniq.Services.Flashcards.Domain;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Edvaniq.Services.Flashcards.Infrastructure;

// Forgets what the team decided, except which mistakes must not become a card again
public sealed partial class ReportDecisionRetention(IServiceScopeFactory scopes, TimeProvider time, ILogger<ReportDecisionRetention> logger)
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
        var cutoff = time.GetUtcNow().UtcDateTime.AddDays(-ReportDecision.RetentionDays);
        using var scope = scopes.CreateScope();
        var old = scope.ServiceProvider.GetRequiredService<FlashcardsDbContext>().ReportDecisions
            .IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .Where(decision => decision.DecidedAt < cutoff);

        // First, without its time such a row isn't old anymore and stays
        old.Where(decision => decision.Verdict == ReportVerdict.Deleted && decision.QuestionId != null)
            .ExecuteUpdate(update => update
                .SetProperty(decision => decision.Reason, (ReportReason?)null)
                .SetProperty(decision => decision.FlaggedAt, (DateTime?)null)
                .SetProperty(decision => decision.DecidedAt, (DateTime?)null));
        return old.ExecuteDelete();
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Retention forgot {Decisions} decisions on reports")]
    private partial void LogDeleted(int decisions);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Retention of decisions on reports failed")]
    private partial void LogFailed(Exception exception);
}