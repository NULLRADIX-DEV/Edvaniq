using System.Net.Mail;

using Edvaniq.Services.Identity.Application;
using Edvaniq.Services.Identity.Domain;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Edvaniq.Services.Identity.Infrastructure.Mail;

internal sealed class MailOutbox(IdentityDbContext db) : IMailOutbox
{
    public void Add(OutgoingMail mail) => db.OutgoingMails.Add(mail);

    public Task<bool> AnyWaitingForAsync(Guid accountId, MailKind kind, CancellationToken cancellationToken) =>
        db.OutgoingMails.AnyAsync(mail => mail.AccountId == accountId && mail.Kind == kind && mail.SentAt == null, cancellationToken);

    public Task<bool> AnyWaitingSinceAsync(DateTime before, CancellationToken cancellationToken) =>
        db.OutgoingMails.AnyAsync(
            mail => mail.Kind != MailKind.DeletionNotice && mail.Kind != MailKind.ApprovalRevoked && mail.SentAt == null && mail.CreatedAt <= before, cancellationToken);

    public async Task<IReadOnlyList<DateTime>> AskedSinceAsync(Guid accountId, DateTime since, CancellationToken cancellationToken) =>
        await db.OutgoingMails
            .Where(mail => mail.AccountId == accountId && mail.Kind != MailKind.DeletionNotice && mail.Kind != MailKind.ApprovalRevoked && mail.CreatedAt >= since)
            .OrderByDescending(mail => mail.CreatedAt)
            .Select(mail => mail.CreatedAt)
            .ToListAsync(cancellationToken);
}

// Sends the outbox (#248), text and token made only at sending, see docs/tokens.md "System-Mails"
public sealed partial class MailDispatcher(
    IServiceScopeFactory scopes, IOptions<MailOptions> options, MailLinks links, TimeProvider time, ILogger<MailDispatcher> logger,
    IMailSender? sender = null) : BackgroundService
{
    public const int Batch = 20;

    private static readonly TimeSpan WaitingReport = TimeSpan.FromHours(1);

    private DateTime? reportedWaitingAt;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.Dispatch)
        {
            return;
        }

        try
        {
            while (true)
            {
                try
                {
                    await SendDueAsync(stoppingToken);
                }
                catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
                {
                    LogRoundFailed(logger, exception.GetType().Name, options.Value.Interval);
                }

                await Task.Delay(options.Value.Interval, time, stoppingToken);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    // One round: drops what is too old, then sends what is due. Returns how many were sent. The database calls are
    // synchronous on purpose, MySql.Data's OpenAsync can hang forever (like the OutboxDispatcher).
    public async Task<int> SendDueAsync(CancellationToken cancellationToken)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var now = time.GetUtcNow().UtcDateTime;

        var notices = db.OutgoingMails.Count(mail =>
            (mail.Kind == MailKind.DeletionNotice || mail.Kind == MailKind.ApprovalRevoked) && mail.SentAt == null && mail.CreatedAt <= now - OutgoingMail.MaxAge);
        var expired = db.OutgoingMails.Where(mail => mail.SentAt == null && mail.CreatedAt <= now - OutgoingMail.MaxAge).ExecuteDelete();
        db.OutgoingMails.Where(mail => mail.SentAt != null && mail.CreatedAt <= now - OutgoingMail.MaxAge).ExecuteDelete();
        if (expired > 0)
        {
            LogExpired(logger, expired, OutgoingMail.MaxAge);
        }

        if (notices > 0)
        {
            LogNoticesFailed(logger, notices, OutgoingMail.MaxAge);
        }

        if (sender is null)
        {
            var waiting = db.OutgoingMails.Count(mail => mail.SentAt == null);
            if (waiting > 0 && (reportedWaitingAt is null || now - reportedWaitingAt >= WaitingReport))
            {
                LogNoMailService(logger, waiting);
                reportedWaitingAt = now;
            }

            return 0;
        }

        var due = db.OutgoingMails.Where(mail => mail.SentAt == null && mail.DueAt <= now).OrderBy(mail => mail.DueAt).Take(Batch).ToList();
        var sent = 0;
        // The notice to the old address goes before the link to the new one
        foreach (var mail in due.OrderBy(mail => mail.Kind == MailKind.EmailChange))
        {
            if (await SendAsync(db, mail, cancellationToken))
            {
                sent++;
            }

            db.SaveChanges();
        }

        return sent;
    }

    private async Task<bool> SendAsync(IdentityDbContext db, OutgoingMail mail, CancellationToken cancellationToken)
    {
        var account = db.Accounts.Single(item => item.Id == mail.AccountId);
        if (IsObsolete(mail, account))
        {
            // Confirmed by hand, suspended or a new address withdrawn in the meantime
            db.OutgoingMails.Remove(mail);
            return false;
        }

        var now = time.GetUtcNow().UtcDateTime;
        var isNotice = mail.Kind is MailKind.DeletionNotice or MailKind.ApprovalRevoked;
        if (isNotice && AccountRetention.NoticeDue(account, now) != mail.Kind)
        {
            // Logged in, approved again or suspended in the meantime
            db.OutgoingMails.Remove(mail);
            return false;
        }

        AccountToken? token = null;
        string? value = null;
        if (SystemMails.TokenOf(mail.Kind) is { } purpose)
        {
            using var transaction = db.Database.BeginTransaction();
            if (purpose == TokenPurpose.EmailChange)
            {
                // Waits for a correction at the same time, its address is the one that counts
                db.Database.ExecuteSqlInterpolated($"SELECT Id FROM Accounts WHERE Email = {account.Email} FOR UPDATE");
                db.Entry(account).Reload();
                if (IsObsolete(mail, account))
                {
                    db.OutgoingMails.Remove(mail);
                    db.SaveChanges();
                    transaction.Commit();
                    return false;
                }

                if (db.OutgoingMails.Any(item =>
                    item.AccountId == account.Id && item.Kind == MailKind.EmailChangeNotice && item.SentAt == null))
                {
                    // The old address must hear of the change before anyone can confirm it
                    return false;
                }
            }

            // Saved first, a mail that arrives despite an error still has a working link
            (token, value) = AccountToken.Create(account, purpose, now);
            db.AccountTokens.Add(token);
            db.SaveChanges();
            transaction.Commit();
        }

        var to = mail.Kind == MailKind.EmailChange ? account.PendingEmail! : account.Email!;
        var content = SystemMails.Write(
            mail.Kind, links, value, isNotice ? AccountRetention.DeletedFrom(account, now) : null);
        try
        {
            await sender!.SendAsync(new MailMessage(to, content.Subject, content.Body), cancellationToken);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            if (mail.Kind == MailKind.EmailChangeNotice && IsRefusedForGood(exception))
            {
                // The old mailbox is gone, often the very reason for the change
                db.OutgoingMails.Remove(mail);
                LogRefused(logger, mail.Id, mail.Kind, ReasonOf(exception));
                return false;
            }

            if (isNotice && IsRefused(exception))
            {
                mail.Refuse();

                // Counts only while other mails get through, else the service may be the problem
                if (db.OutgoingMails.Any(other => other.AccountId != account.Id && other.SentAt != null))
                {
                    account.DeletionNoticeRefused(now);
                }
            }
            else
            {
                mail.Postpone(now);
            }

            LogFailed(logger, mail.Id, mail.Kind, mail.Attempts, ReasonOf(exception), mail.DueAt);
            return false;
        }

        if (token is not null)
        {
            // The newest link holds, every older one of the same purpose is replaced.
            foreach (var older in db.AccountTokens.Where(item =>
                item.AccountId == account.Id && item.Purpose == token.Purpose && item.UsedAt == null && item.Id != token.Id))
            {
                older.Use(now);
            }
        }

        if (isNotice)
        {
            account.DeletionNoticeSent(now);
        }

        mail.Sent(now);
        LogSent(logger, mail.Id, mail.Kind, mail.Attempts);
        return true;
    }

    private static bool IsObsolete(OutgoingMail mail, Account account) => mail.Kind switch
    {
        MailKind.Confirmation => account.SuspendedAt is not null || account.Status != AccountStatus.Unconfirmed,
        MailKind.PasswordReset => account.SuspendedAt is not null,
        MailKind.EmailChange or MailKind.EmailChangeNotice => account.PendingEmail is null,
        _ => false,
    };

    [LoggerMessage(EventId = 34100, Level = LogLevel.Information, Message = "Mail {MailId} ({Kind}) is sent after {Attempts} attempts")]
    private static partial void LogSent(ILogger logger, Guid mailId, MailKind kind, int attempts);

    // Type and status code only: a message could quote the address.
    private static string ReasonOf(Exception exception) => exception switch
    {
        // SmtpClient swallows the refused login, the next command then gets a 530
        SmtpException { StatusCode: SmtpStatusCode.MustIssueStartTlsFirst } => "SmtpException, login refused",
        SmtpException smtp => $"SmtpException {smtp.StatusCode}",
        _ => exception.GetType().Name,
    };

    // A 5xx to the recipient, another attempt gets the same answer.
    private static bool IsRefusedForGood(Exception exception) =>
        exception is SmtpFailedRecipientException { StatusCode: >= SmtpStatusCode.MailboxUnavailable };

    // The server knows no such mailbox, a full one doesn't count
    private static bool IsRefused(Exception exception) => exception is SmtpFailedRecipientException
    {
        StatusCode: SmtpStatusCode.MailboxUnavailable or SmtpStatusCode.UserNotLocalTryAlternatePath or SmtpStatusCode.MailboxNameNotAllowed,
    };

    [LoggerMessage(EventId = 34105, Level = LogLevel.Warning, Message = "Mail {MailId} ({Kind}) is refused for good ({Error}) and dropped")]
    private static partial void LogRefused(ILogger logger, Guid mailId, MailKind kind, string error);

    [LoggerMessage(EventId = 34101, Level = LogLevel.Warning, Message = "Mail {MailId} ({Kind}) failed {Attempts} times ({Error}), next attempt at {DueAt:o}")]
    private static partial void LogFailed(ILogger logger, Guid mailId, MailKind kind, int attempts, string error, DateTime dueAt);

    [LoggerMessage(EventId = 34102, Level = LogLevel.Warning, Message = "{Count} mails were older than {MaxAge} and are dropped unsent")]
    private static partial void LogExpired(ILogger logger, int count, TimeSpan maxAge);

    [LoggerMessage(EventId = 34103, Level = LogLevel.Warning, Message = "No mail service is set up, {Count} mails wait")]
    private static partial void LogNoMailService(ILogger logger, int count);

    [LoggerMessage(EventId = 34104, Level = LogLevel.Error, Message = "A round of mails failed ({Error}), the next starts in {Interval}")]
    private static partial void LogRoundFailed(ILogger logger, string error, TimeSpan interval);

    [LoggerMessage(EventId = 34106, Level = LogLevel.Warning, Message = "{Count} deletion notices could not be sent within {MaxAge}")]
    private static partial void LogNoticesFailed(ILogger logger, int count, TimeSpan maxAge);
}