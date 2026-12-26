using Edvaniq.Services.Identity.Domain;

namespace Edvaniq.Services.Identity.Application;

// The operator corrects what a user account says about its user, the flow is in docs/tokens.md.
public sealed class AccountCorrection(
    IAccounts accounts, IAccountTokens tokens, IMailOutbox outbox, SystemMails mails, IIdentityTransactions transactions, TimeProvider time)
{
    // The new address counts after its link, the current one again withdraws a waiting change.
    public async Task<CorrectionResult> CorrectEmailAsync(string? login, string? newEmail, CancellationToken cancellationToken)
    {
        if (AccountEmail.Normalize(newEmail) is not { } email || !AccountEmail.CanGetMail(email))
        {
            return new CorrectionResult(CorrectionOutcome.Invalid);
        }

        if (AccountEmail.Normalize(login) is not { } current)
        {
            return new CorrectionResult(CorrectionOutcome.NoAccount);
        }

        await using var transaction = await transactions.BeginAsync(cancellationToken);
        await accounts.LockByEmailAsync(current, cancellationToken);
        if (await accounts.FindByEmailAsync(current, cancellationToken) is not { } account)
        {
            return new CorrectionResult(CorrectionOutcome.NoAccount);
        }

        var withdraws = email == account.Email;
        if (!withdraws && await accounts.FindByEmailAsync(email, cancellationToken) is { HoldsEmail: true })
        {
            return new CorrectionResult(CorrectionOutcome.Taken, account.Id);
        }

        account.RequestEmail(withdraws ? null : email);
        await tokens.RevokeAsync(account.Id, TokenPurpose.EmailChange, time.GetUtcNow().UtcDateTime, cancellationToken);
        if (!withdraws)
        {
            await QueueAsync(account, cancellationToken);
        }

        await accounts.SaveAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new CorrectionResult(withdraws ? CorrectionOutcome.Withdrawn : CorrectionOutcome.AwaitsConfirmation, account.Id);
    }

    public async Task<CorrectionResult> CorrectPseudonymAsync(string? login, string? pseudonym, CancellationToken cancellationToken)
    {
        if (AccountProfile.NormalizePseudonym(pseudonym) is not { } normalized)
        {
            return new CorrectionResult(CorrectionOutcome.Invalid);
        }

        if (await FindAsync(login, cancellationToken) is not { } account)
        {
            return new CorrectionResult(CorrectionOutcome.NoAccount);
        }

        account.CorrectPseudonym(normalized);
        await accounts.SaveAsync(cancellationToken);
        return new CorrectionResult(CorrectionOutcome.Corrected, account.Id);
    }

    public async Task<CorrectionResult> CorrectBirthYearAsync(string? login, int birthYear, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow().UtcDateTime;
        var currentYear = now.Year;
        if (!AccountProfile.IsPlausibleBirthYear(birthYear, currentYear))
        {
            return new CorrectionResult(
                AccountProfile.IsTooYoung(birthYear, currentYear) ? CorrectionOutcome.TooYoung : CorrectionOutcome.Invalid);
        }

        if (await FindAsync(login, cancellationToken) is not { } account)
        {
            return new CorrectionResult(CorrectionOutcome.NoAccount);
        }

        var wasActive = account.Status == AccountStatus.Active;
        account.CorrectBirthYear(birthYear, now);
        if (wasActive && account.Status == AccountStatus.AwaitingApproval)
        {
            mails.DeletionNotice(account, MailKind.ApprovalRevoked);
        }

        await accounts.SaveAsync(cancellationToken);
        return new CorrectionResult(
            account.Status == AccountStatus.AwaitingApproval ? CorrectionOutcome.AwaitsApproval : CorrectionOutcome.Corrected, account.Id);
    }

    // A waiting mail goes to the newest address anyway, an address never confirmed hears nothing.
    private async Task QueueAsync(Account account, CancellationToken cancellationToken)
    {
        if (account.Status != AccountStatus.Unconfirmed
            && !await outbox.AnyWaitingForAsync(account.Id, MailKind.EmailChangeNotice, cancellationToken))
        {
            mails.EmailChangeNotice(account);
        }

        if (!await outbox.AnyWaitingForAsync(account.Id, MailKind.EmailChange, cancellationToken))
        {
            mails.EmailChange(account);
        }
    }

    private async Task<Account?> FindAsync(string? login, CancellationToken cancellationToken) =>
        AccountEmail.Normalize(login) is { } email ? await accounts.FindByEmailAsync(email, cancellationToken) : null;
}

public sealed record CorrectionResult(CorrectionOutcome Outcome, Guid? AccountId = null);

public enum CorrectionOutcome
{
    Corrected,

    // The new address got its link.
    AwaitsConfirmation,

    Withdrawn,

    // A minor now, the operator's approval is missing.
    AwaitsApproval,

    Invalid,

    // Below the minimum age, such an account can only be deleted.
    TooYoung,

    // Another confirmed account has the address.
    Taken,

    NoAccount,
}