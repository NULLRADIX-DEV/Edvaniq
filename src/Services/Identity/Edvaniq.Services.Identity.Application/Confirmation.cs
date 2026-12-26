using Edvaniq.Services.Identity.Domain;

namespace Edvaniq.Services.Identity.Application;

public enum ConfirmResult
{
    Confirmed,
    Invalid,
    Expired,
    Used,

    // The link to a corrected address, only the operator starts a new one.
    ChangeExpired,
}

// Confirms a new account's address (#250), flow and resend limits in docs/tokens.md
public sealed class Confirmation(
    IAccounts accounts, IAccountTokens tokens, IMailOutbox outbox, SystemMails mails, IIdentityTransactions transactions, TimeProvider time)
{
    // Gives a new account its first link, saved with the account. The link and its token come when the mail is sent.
    public void Send(Account account) => mails.Confirmation(account);

    // A link holds once: of two uses at once, exactly one takes the token (TryUseAsync), the other finds it used.
    public async Task<ConfirmResult> ConfirmAsync(string? value, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return ConfirmResult.Invalid;
        }

        var hash = AccountToken.HashOf(value.Trim());
        var now = time.GetUtcNow().UtcDateTime;
        await using var transaction = await transactions.BeginAsync(cancellationToken);
        if (await tokens.TryUseAsync(hash, TokenPurpose.Confirmation, now, cancellationToken) is not { } accountId)
        {
            if (await tokens.TryUseAsync(hash, TokenPurpose.EmailChange, now, cancellationToken) is { } changingId)
            {
                return await TakeNewEmailAsync(changingId, transaction, now, cancellationToken);
            }

            return await tokens.FindByHashAsync(hash, cancellationToken) switch
            {
                { Purpose: TokenPurpose.Confirmation or TokenPurpose.EmailChange, UsedAt: not null } => ConfirmResult.Used,
                { Purpose: TokenPurpose.Confirmation } => ConfirmResult.Expired,
                { Purpose: TokenPurpose.EmailChange } => ConfirmResult.ChangeExpired,
                _ => ConfirmResult.Invalid,
            };
        }

        // Without a commit the link stays unused, for the time after a suspension
        var account = await accounts.FindByIdAsync(accountId, cancellationToken);
        if (account is { SuspendedAt: not null })
        {
            return ConfirmResult.Invalid;
        }

        var confirmed = account?.Confirm(now) ?? false;
        await accounts.SaveAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return confirmed ? ConfirmResult.Confirmed : ConfirmResult.Used;
    }

    // Keeps nothing if the address is taken, the unique index decides between two at once.
    private async Task<ConfirmResult> TakeNewEmailAsync(
        Guid accountId, IIdentityTransaction transaction, DateTime now, CancellationToken cancellationToken)
    {
        if (await accounts.FindByIdAsync(accountId, cancellationToken) is not { PendingEmail: { } email, SuspendedAt: null } account)
        {
            return ConfirmResult.Invalid;
        }

        if (await accounts.FindByEmailAsync(email, cancellationToken) is { } holder)
        {
            // Like at registration, an unconfirmed account doesn't hold the address.
            if (holder.HoldsEmail)
            {
                return ConfirmResult.Invalid;
            }

            accounts.Remove(holder);
            if (!await accounts.SaveUnlessGoneAsync(cancellationToken))
            {
                return ConfirmResult.Invalid;
            }
        }

        account.TakePendingEmail(now);

        // No link sent to the old address may open the account anymore.
        await tokens.RevokeAsync(account.Id, TokenPurpose.PasswordReset, now, cancellationToken);
        await tokens.RevokeAsync(account.Id, TokenPurpose.Confirmation, now, cancellationToken);
        if (!await accounts.SaveUnlessTakenAsync(cancellationToken))
        {
            return ConfirmResult.Invalid;
        }

        await transaction.CommitAsync(cancellationToken);
        return ConfirmResult.Confirmed;
    }

    // Always the same answer: whether the address has an account, is confirmed already or asked too often stays unsaid.
    // The account's row is locked while its limits are checked, so asking many times at once counts like one after the
    // other. A mail still waiting to go out is not doubled. Returns whether mails come late.
    public async Task<bool> ResendAsync(string? email, CancellationToken cancellationToken)
    {
        if (AccountEmail.Normalize(email) is { } normalized)
        {
            await using var transaction = await transactions.BeginAsync(cancellationToken);
            await accounts.LockByEmailAsync(normalized, cancellationToken);
            var account = await accounts.FindByEmailAsync(normalized, cancellationToken) is { Status: AccountStatus.Unconfirmed, SuspendedAt: null } found
                ? found
                : null;
            var waiting = await outbox.AnyWaitingForAsync(account?.Id ?? Guid.Empty, MailKind.Confirmation, cancellationToken);
            if (await mails.TryAsync(waiting ? null : account, MailKind.Confirmation, cancellationToken))
            {
                await accounts.SaveAsync(cancellationToken);
            }

            await transaction.CommitAsync(cancellationToken);
        }

        return await mails.DelayedAsync(cancellationToken);
    }

    // The operator's confirmation (account confirm <email>), with the same age rule. False if there is no such
    // unconfirmed account.
    public async Task<bool> ConfirmByOperatorAsync(string email, CancellationToken cancellationToken)
    {
        if (AccountEmail.Normalize(email) is not { } normalized
            || await accounts.FindByEmailAsync(normalized, cancellationToken) is not { } account
            || !account.Confirm(time.GetUtcNow().UtcDateTime))
        {
            return false;
        }

        await accounts.SaveAsync(cancellationToken);
        return true;
    }
}