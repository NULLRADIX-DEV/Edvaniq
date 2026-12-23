using Edvaniq.BuildingBlocks.Application;
using Edvaniq.Services.Identity.Application;
using Edvaniq.Services.Identity.Contracts;
using Edvaniq.Services.Identity.Domain;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Edvaniq.Services.Identity.Infrastructure;

// Asks the services about open deletions. Sync DB calls, OpenAsync can hang.
public sealed partial class DeletionTracker(
    IServiceScopeFactory scopes,
    IDeletionConfirmations confirmations,
    IConfiguration configuration,
    TimeProvider time,
    ILogger<DeletionTracker> logger) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    public static readonly TimeSpan AskTimeout = TimeSpan.FromSeconds(5);

    public static readonly TimeSpan AlarmEvery = TimeSpan.FromHours(1);

    // As long as a backup lives, #546 needs the hash that long.
    public static readonly TimeSpan CompletedFor = TimeSpan.FromDays(30);

    // Tests switch the rounds in the background off and run them by hand.
    public const string Switch = "Deletion:Track";

    private DateTime? lastAlarm;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!configuration.GetValue(Switch, true))
        {
            return;
        }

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
                    LogFailed(logger, exception.GetType().Name, Interval);
                }

                await Task.Delay(Interval, time, stoppingToken);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    public async Task RunOnceAsync(CancellationToken cancellationToken)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var expired = time.GetUtcNow().UtcDateTime - CompletedFor;
        db.DeletionOperations.Where(operation => operation.CompletedAt <= expired).ExecuteDelete();

        var open = db.DeletionOperations
            .Include(operation => operation.Confirmations)
            .Where(operation => operation.CompletedAt == null)
            .OrderBy(operation => operation.RequestedAt)
            .ToList();
        if (open.Count == 0)
        {
            lastAlarm = null;
            return;
        }

        // Side by side, a service that hangs holds up no other.
        var answers = await Task.WhenAll(open
            .SelectMany(operation => operation.Confirmations
                .Where(confirmation => confirmation.ConfirmedAt is null)
                .Select(confirmation => (confirmation.Service, Operation: operation)))
            .GroupBy(missing => missing.Service, missing => missing.Operation)
            .Select(missing => AskAsync(missing.Key, [.. missing], cancellationToken)));

        var now = time.GetUtcNow().UtcDateTime;
        foreach (var (service, operation) in answers.SelectMany(confirmed => confirmed))
        {
            operation.Confirm(service, now);
        }

        var outbox = scope.ServiceProvider.GetRequiredService<IEventOutbox>();
        foreach (var operation in open)
        {
            if (operation.RepeatIfDue(now))
            {
                outbox.Add(new UserDeleted(operation.UserId!));
            }
        }

        db.SaveChanges();
        Alarm(open.Count(operation => operation.IsOverdue(now)), now);
    }

    // After the first failure the service gets a break until the next round.
    private async Task<List<(string Service, DeletionOperation Operation)>> AskAsync(
        string service, IReadOnlyList<DeletionOperation> operations, CancellationToken cancellationToken)
    {
        var confirmed = new List<(string, DeletionOperation)>();
        foreach (var operation in operations)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(AskTimeout);
            try
            {
                if (await confirmations.IsConfirmedAsync(service, operation.UserHash, timeout.Token))
                {
                    confirmed.Add((service, operation));
                }
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                LogNoAnswer(logger, service, exception.GetType().Name);
                break;
            }
        }

        return confirmed;
    }

    private void Alarm(int overdue, DateTime now)
    {
        if (overdue == 0)
        {
            lastAlarm = null;
        }
        else if (lastAlarm is null || now >= lastAlarm + AlarmEvery)
        {
            lastAlarm = now;
            LogOverdue(logger, overdue);
        }
    }

    // The server's watch reads the count from the end of the line.
    [LoggerMessage(EventId = 53500, EventName = "AccountDeletionsOverdue", Level = LogLevel.Error, Message = "Account deletions not confirmed within 24 hours: {Count}")]
    private static partial void LogOverdue(ILogger logger, int count);

    [LoggerMessage(EventId = 53501, EventName = "AccountDeletionRoundFailed", Level = LogLevel.Error, Message = "Checking the open account deletions failed ({Error}), the next round starts in {Interval}")]
    private static partial void LogFailed(ILogger logger, string error, TimeSpan interval);

    [LoggerMessage(EventId = 53502, EventName = "AccountDeletionNoAnswer", Level = LogLevel.Warning, Message = "{Service} did not say whether it deleted the accounts ({Error})")]
    private static partial void LogNoAnswer(ILogger logger, string service, string error);
}