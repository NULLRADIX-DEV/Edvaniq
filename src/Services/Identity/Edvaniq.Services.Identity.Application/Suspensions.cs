using System.Security.Cryptography;

using Edvaniq.Services.Identity.Domain;

namespace Edvaniq.Services.Identity.Application;

// The operator shuts any account and opens it again, the effects are in docs/tokens.md.
public sealed class Suspensions(IAccounts accounts, IAccountTokens tokens, TimeProvider time)
{
    // Null without such an account.
    public async Task<SuspensionResult?> SuspendAsync(string? login, CancellationToken cancellationToken)
    {
        if (await accounts.FindByLoginAsync(login, cancellationToken) is not { } account)
        {
            return null;
        }

        var now = time.GetUtcNow().UtcDateTime;
        if (!account.Suspend(now))
        {
            return new SuspensionResult(SuspensionOutcome.Unchanged, account.Id);
        }

        // A change of address under way could be a thief's, only one started from now on counts.
        var withdraws = account.PendingEmail is not null;
        account.RequestEmail(null);
        await tokens.RevokeAsync(account.Id, TokenPurpose.EmailChange, now, cancellationToken);
        await accounts.SaveAsync(cancellationToken);
        return new SuspensionResult(withdraws ? SuspensionOutcome.ChangedAndWithdrawn : SuspensionOutcome.Changed, account.Id);
    }

    // With voidPassword only a reset by mail leads back in. Null without such an account.
    public async Task<SuspensionResult?> UnsuspendAsync(string? login, bool voidPassword, CancellationToken cancellationToken)
    {
        if (await accounts.FindByLoginAsync(login, cancellationToken) is not { } account)
        {
            return null;
        }

        // The reset would still go to the old address.
        if (voidPassword && account is { SuspendedAt: not null, PendingEmail: not null })
        {
            return new SuspensionResult(SuspensionOutcome.AddressWaits, account.Id);
        }

        if (!account.Unsuspend(time.GetUtcNow().UtcDateTime))
        {
            return new SuspensionResult(SuspensionOutcome.Unchanged, account.Id);
        }

        if (voidPassword)
        {
            account.SetPasswordHash(PasswordHasher.Hash(RandomNumberGenerator.GetHexString(64)));
            await tokens.RevokeAsync(account.Id, TokenPurpose.PasswordReset, time.GetUtcNow().UtcDateTime, cancellationToken);
        }

        await accounts.SaveAsync(cancellationToken);
        return new SuspensionResult(SuspensionOutcome.Changed, account.Id);
    }
}

public sealed record SuspensionResult(SuspensionOutcome Outcome, Guid AccountId);

public enum SuspensionOutcome
{
    Changed,

    // Suspended, and a change of address under way ended with it.
    ChangedAndWithdrawn,

    Unchanged,

    // Still suspended, the new address has to be confirmed or withdrawn first.
    AddressWaits,
}