using Edvaniq.Services.Identity.Application;
using Edvaniq.Services.Identity.Domain;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

using MySql.Data.MySqlClient;

namespace Edvaniq.Services.Identity.Infrastructure;

// Drops unconfirmed and unused accounts and old links, sync DB calls as OpenAsync can hang
public sealed partial class AccountSweep(
    IServiceScopeFactory scopes, IConfiguration configuration, TimeProvider time, ILogger<AccountSweep> logger) : BackgroundService
{
    public static readonly TimeSpan UnconfirmedFor = TimeSpan.FromDays(7);

    public static readonly TimeSpan ExpiredFor = TimeSpan.FromDays(7);

    public static readonly TimeSpan Interval = TimeSpan.FromHours(1);

    // Limits the damage of a wrong clock or date
    public const int UnusedPerRound = 50;

    private const int NoReferencedRow = 1452;

    // Tests switch the rounds in the background off and sweep by hand.
    public const string Switch = "Accounts:Sweep";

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
                    Sweep();
                    await SweepUnusedAsync(stoppingToken);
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

    // One round. Returns how many accounts and links went.
    public (int Accounts, int Links) Sweep()
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var now = time.GetUtcNow().UtcDateTime;

        var accounts = db.Accounts
            .Where(account => account.Kind == AccountKind.User && account.Status == AccountStatus.Unconfirmed
                && account.SuspendedAt == null && account.CreatedAt <= now - UnconfirmedFor)
            .ExecuteDelete();
        if (accounts > 0)
        {
            LogAccounts(logger, accounts, UnconfirmedFor);
        }

        var links = db.AccountTokens
            .Where(token => token.ExpiresAt <= now - ExpiredFor)
            .ExecuteDelete();
        if (links > 0)
        {
            LogLinks(logger, links);
        }

        // A corrected address nobody confirmed goes with its link, a suspended account keeps it as a guard.
        var changes = db.Accounts
            .Where(account => account.PendingEmail != null && account.SuspendedAt == null
                && !db.AccountTokens.Any(token => token.AccountId == account.Id
                    && token.Purpose == TokenPurpose.EmailChange && token.UsedAt == null && token.ExpiresAt > now)
                && !db.OutgoingMails.Any(mail => mail.AccountId == account.Id && mail.Kind == MailKind.EmailChange && mail.SentAt == null))
            .ExecuteUpdate(set => set.SetProperty(account => account.PendingEmail, (string?)null));
        if (changes > 0)
        {
            LogChanges(logger, changes);
        }

        return (accounts, links);
    }

    // One round, returns how many accounts went and how many get a notice
    public async Task<(int Deleted, int Noticed)> SweepUnusedAsync(CancellationToken cancellationToken)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var now = time.GetUtcNow().UtcDateTime;
        var today = AccountRetention.DayOf(now);

        // Nobody knows the last login of older accounts, their time starts now
        db.Accounts
            .Where(account => account.Kind == AccountKind.User && account.Status != AccountStatus.Unconfirmed && account.UnusedSince == null)
            .ExecuteUpdate(update => update.SetProperty(account => account.UnusedSince, today));

        var approvalBefore = today.AddDays(-AccountRetention.ApprovalDays);
        var unusedUntil = today.AddMonths(-AccountRetention.NoticeAfterMonths);
        var unused = db.Accounts.AsNoTracking()
            .Where(account => account.Kind == AccountKind.User && account.SuspendedAt == null
                && (account.Status == AccountStatus.AwaitingApproval && (account.UnusedSince < approvalBefore || account.ApprovalRevokedAt != null)
                    || account.Status == AccountStatus.Active && account.UnusedSince <= unusedUntil))
            .OrderBy(account => account.UnusedSince)
            .ToList();

        var deleted = 0;
        foreach (var account in unused.Where(account => AccountRetention.DeletionDue(account, now)).Take(UnusedPerRound))
        {
            if (await DeleteIfStillDueAsync(account.Id, cancellationToken))
            {
                deleted++;
            }
        }

        if (deleted > 0)
        {
            LogUnused(logger, deleted);
        }

        var waiting = db.OutgoingMails
            .Where(mail => (mail.Kind == MailKind.DeletionNotice || mail.Kind == MailKind.ApprovalRevoked) && mail.SentAt == null)
            .Select(mail => mail.AccountId)
            .ToHashSet();
        var noticed = unused
            .Where(account => AccountRetention.NoticeDue(account, now) is not null
                && !AccountRetention.DeletionDue(account, now)
                && !waiting.Contains(account.Id))
            .Take(UnusedPerRound)
            .Count(account => QueueNotice(account, AccountRetention.NoticeDue(account, now)!.Value));
        return (deleted, noticed);
    }

    // Saved one by one, an account that is gone by now costs only its own notice
    public bool QueueNotice(Account account, MailKind kind)
    {
        using var scope = scopes.CreateScope();
        scope.ServiceProvider.GetRequiredService<SystemMails>().DeletionNotice(account, kind);
        try
        {
            scope.ServiceProvider.GetRequiredService<IdentityDbContext>().SaveChanges();
            return true;
        }
        catch (DbUpdateException exception) when (exception.InnerException is MySqlException { Number: NoReferencedRow })
        {
            return false;
        }
    }

    // Checks again under a lock, a login at the same moment wins
    public async Task<bool> DeleteIfStillDueAsync(Guid accountId, CancellationToken cancellationToken)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        using var transaction = db.Database.BeginTransaction();
        var account = db.Accounts.FromSql($"SELECT * FROM Accounts WHERE Id = {accountId} FOR UPDATE").AsEnumerable().SingleOrDefault();
        if (account is null
            || !AccountRetention.DeletionDue(account, time.GetUtcNow().UtcDateTime)
            || !await scope.ServiceProvider.GetRequiredService<AccountDeletion>().DeleteAsync(accountId, DeletionTrigger.Retention, cancellationToken))
        {
            return false;
        }

        transaction.Commit();
        return true;
    }

    [LoggerMessage(EventId = 34110, Level = LogLevel.Information, Message = "{Count} accounts not confirmed within {Age} are deleted")]
    private static partial void LogAccounts(ILogger logger, int count, TimeSpan age);

    [LoggerMessage(EventId = 34111, Level = LogLevel.Information, Message = "{Count} expired links are deleted")]
    private static partial void LogLinks(ILogger logger, int count);

    [LoggerMessage(EventId = 34113, Level = LogLevel.Information, Message = "{Count} new addresses nobody confirmed are dropped")]
    private static partial void LogChanges(ILogger logger, int count);

    [LoggerMessage(EventId = 34112, Level = LogLevel.Error, Message = "Clearing up accounts failed ({Error}), the next round starts in {Interval}")]
    private static partial void LogFailed(ILogger logger, string error, TimeSpan interval);

    [LoggerMessage(EventId = 34114, Level = LogLevel.Information, Message = "{Count} accounts without approval or login are deleted")]
    private static partial void LogUnused(ILogger logger, int count);
}