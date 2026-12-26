using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Edvaniq.Services.Planning.Infrastructure;

// Every deploy pings at least once, old pings prove nothing any more
public sealed partial class PingRetention(IServiceScopeFactory scopes, TimeProvider time, ILogger<PingRetention> logger) : BackgroundService
{
    public const int Days = 30;

    private static readonly TimeSpan FirstRunDelay = TimeSpan.FromMinutes(1);

    private static readonly TimeSpan Interval = TimeSpan.FromHours(6);

    // Sync on purpose, MySql.Data's OpenAsync can hang.
    public int RunOnce()
    {
        var cutoff = time.GetUtcNow().UtcDateTime.AddDays(-Days);
        using var scope = scopes.CreateScope();
        return scope.ServiceProvider.GetRequiredService<PlanningDbContext>().Pings
            .Where(ping => ping.PingedAt < cutoff)
            .ExecuteDelete();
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
                    var deleted = RunOnce();
                    if (deleted > 0)
                    {
                        LogDeleted(deleted);
                    }
                }
                catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
                {
                    LogFailed(exception, Interval);
                }

                await Task.Delay(Interval, time, stoppingToken);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Deleted {Count} old pings")]
    private partial void LogDeleted(int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Deleting old pings failed, trying again in {Interval}")]
    private partial void LogFailed(Exception exception, TimeSpan interval);
}