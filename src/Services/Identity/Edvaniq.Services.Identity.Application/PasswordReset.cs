using Edvaniq.Services.Identity.Domain;

namespace Edvaniq.Services.Identity.Application;

public enum ResetResult
{
    Done,
    Invalid,
    Expired,
    Used,
    PasswordRules,
}

// New password by mail link (#253), same answer for every address, flow in docs/tokens.md
public sealed class PasswordReset(
    IAccounts accounts, IAccountTokens tokens, SystemMails mails, IIdentityTransactions transactions, TimeProvider time)
{
    // Returns whether mails come late, the same for any address.
    public async Task<bool> RequestAsync(string? email, CancellationToken cancellationToken)
    {
        if (AccountEmail.Normalize(email) is { } normalized)
        {
            await using var transaction = await transactions.BeginAsync(cancellationToken);
            await accounts.LockByEmailAsync(normalized, cancellationToken);
            var account = await accounts.FindByEmailAsync(normalized, cancellationToken);
            if (await mails.TryAsync(account is { Status: not AccountStatus.Unconfirmed, SuspendedAt: null } ? account : null, MailKind.PasswordReset, cancellationToken))
            {
                await accounts.SaveAsync(cancellationToken);
            }

            await transaction.CommitAsync(cancellationToken);
        }

        return await mails.DelayedAsync(cancellationToken);
    }

    // The account with its new password, or why not. A password against the rules costs no link.
    public async Task<ResetOutcome> CompleteAsync(string? value, string? password, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return new ResetOutcome(ResetResult.Invalid);
        }

        if (PasswordPolicy.Violation(password) is { } violation)
        {
            return new ResetOutcome(ResetResult.PasswordRules, Detail: violation);
        }

        var hash = AccountToken.HashOf(value.Trim());
        var passwordHash = PasswordHasher.Hash(password!);
        var now = time.GetUtcNow().UtcDateTime;
        await using var transaction = await transactions.BeginAsync(cancellationToken);
        if (await tokens.TryUseAsync(hash, TokenPurpose.PasswordReset, now, cancellationToken) is not { } accountId)
        {
            var result = await tokens.FindByHashAsync(hash, cancellationToken) switch
            {
                { Purpose: TokenPurpose.PasswordReset, UsedAt: not null } => ResetResult.Used,
                { Purpose: TokenPurpose.PasswordReset } => ResetResult.Expired,
                _ => ResetResult.Invalid,
            };
            return new ResetOutcome(result);
        }

        // Without a commit the link stays unused, for the time after a suspension
        if (await accounts.FindByIdAsync(accountId, cancellationToken) is not { SuspendedAt: null } account)
        {
            return new ResetOutcome(ResetResult.Invalid);
        }

        account.SetPasswordHash(passwordHash);
        await tokens.RevokeAsync(account.Id, TokenPurpose.PasswordReset, now, cancellationToken);
        await accounts.SaveAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new ResetOutcome(ResetResult.Done, account);
    }
}

// Detail is the sentence for the user when the password breaks the rules.
public sealed record ResetOutcome(ResetResult Result, Account? Account = null, string? Detail = null);