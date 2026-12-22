using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Edvaniq.Services.Assessment.Infrastructure;

// Logs how many reports are still open, after a start and once a day. A lost line for a new one is made up for here.
public sealed class ReportReminder(IServiceScopeFactory scopes, TimeProvider time, ILogger<ReportReminder> logger) : BackgroundService
{
    private static readonly TimeSpan FirstRunDelay = TimeSpan.FromMinutes(1);

    private static readonly TimeSpan Interval = TimeSpan.FromDays(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(FirstRunDelay, time, stoppingToken);
            while (true)
            {
                try
                {
                    RunOnce();
                }
                catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
                {
                    ReportReminderLog.Failed(logger, exception);
                }

                await Task.Delay(Interval, time, stoppingToken);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    // Synchronous, MySql.Data's OpenAsync can hang forever.
    public void RunOnce()
    {
        using var scope = scopes.CreateScope();
        var open = Reports.Open(scope.ServiceProvider.GetRequiredService<AssessmentDbContext>()).Count();
        if (open > 0)
        {
            ReportReminderLog.Open(logger, open);
        }
    }
}

internal static partial class ReportReminderLog
{
    // The server's watch reads the count from the end of the line.
    [LoggerMessage(EventId = 34201, EventName = "ReportsOpen", Level = LogLevel.Information, Message = "Reports of questions still open: {Count}")]
    public static partial void Open(ILogger logger, int count);

    [LoggerMessage(EventId = 34202, EventName = "ReportReminderFailed", Level = LogLevel.Warning, Message = "Counting the open reports failed")]
    public static partial void Failed(ILogger logger, Exception exception);
}