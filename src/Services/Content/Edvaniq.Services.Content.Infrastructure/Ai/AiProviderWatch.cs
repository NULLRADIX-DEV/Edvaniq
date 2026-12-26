using Edvaniq.BuildingBlocks.AI;
using Edvaniq.Services.Content.Application;
using Edvaniq.Services.Content.Domain;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Edvaniq.Services.Content.Infrastructure.Ai;

internal sealed class AiProviderStatus(ContentDbContext db, TimeProvider time) : IAiProviderStatus
{
    public async Task<AiProviderCheck?> CurrentAsync(CancellationToken cancellationToken) =>
        await db.AiProviderChecks.AsNoTracking().SingleOrDefaultAsync(cancellationToken) is { } check
        && check.IsFresh(time.GetUtcNow().UtcDateTime)
            ? check
            : null;
}

// For the smoke test and the alarms, does nothing with the simulated AI
public sealed class AiProviderWatch(
    IEnumerable<IAiProviderProbe> probes, IServiceScopeFactory scopes, TimeProvider time, ILogger<AiProviderWatch> logger) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(5);

    // The second look after a first failure
    public static readonly TimeSpan Recheck = TimeSpan.FromMinutes(1);

    public async Task<TimeSpan> RunOnceAsync(IAiProviderProbe probe, CancellationToken cancellationToken)
    {
        var heard = await probe.AskAsync(cancellationToken) switch
        {
            AiProviderState.Reachable => AiProviderHealth.Reachable,
            AiProviderState.Unreachable => AiProviderHealth.Unreachable,
            AiProviderState.Refused => AiProviderHealth.Refused,
            _ => AiProviderHealth.Unknown,
        };

        // Sync on purpose, MySql.Data's OpenAsync can hang.
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ContentDbContext>();
        var now = time.GetUtcNow().UtcDateTime;
        var check = db.AiProviderChecks.SingleOrDefault();
        if (check is null)
        {
            check = AiProviderCheck.Start(now);
            db.AiProviderChecks.Add(check);
        }

        var before = check.Record(heard, now);
        db.SaveChanges();
        Log(before, check);
        return check.FailingSince is not null && check.State != AiProviderHealth.Unreachable ? Recheck : Interval;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (probes.LastOrDefault() is not { } probe)
        {
            return;
        }

        try
        {
            while (true)
            {
                var next = Interval;
                try
                {
                    next = await RunOnceAsync(probe, stoppingToken);
                }
                catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
                {
                    ContentLog.AiProviderCheckFailed(logger, exception, Interval);
                }

                await Task.Delay(next, time, stoppingToken);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    // The alarms count these lines, a lasting problem has to come up every round
    private void Log(AiProviderHealth before, AiProviderCheck check)
    {
        switch (check.State)
        {
            case AiProviderHealth.Unreachable:
                ContentLog.AiProviderUnreachable(logger, check.Since);
                break;
            case AiProviderHealth.Refused:
                ContentLog.AiProviderRefused(logger, check.Since);
                break;
            case AiProviderHealth.Reachable when before is AiProviderHealth.Unreachable or AiProviderHealth.Refused:
                ContentLog.AiProviderBack(logger, before);
                break;
            case AiProviderHealth.Unknown when before != AiProviderHealth.Unknown:
                ContentLog.AiProviderUnknown(logger);
                break;
        }
    }
}