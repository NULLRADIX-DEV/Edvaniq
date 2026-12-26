using System.Security.Cryptography;

using Edvaniq.Services.Identity.Domain;

namespace Edvaniq.Services.Identity.Application;

// The operator shuts any account and opens it again, the effects are in docs/tokens.md.
public sealed class Suspensions(IAccounts accounts, IAccountTokens tokens, TimeProvider time)
{
    public Task<SuspensionResult?> SuspendAsync(string? login, CancellationToken cancellationToken) =>
        ChangeAsync(login, account => account.Suspend(time.GetUtcNow().UtcDateTime), false, cancellationToken);

    // With voidPassword only a reset by mail leads back in.
    public Task<SuspensionResult?> UnsuspendAsync(string? login, bool voidPassword, CancellationToken cancellationToken) =>
        ChangeAsync(login, account => account.Unsuspend(), voidPassword, cancellationToken);

    // Null without such an account.
    private async Task<SuspensionResult?> ChangeAsync(
        string? login, Func<Account, bool> change, bool voidPassword, CancellationToken cancellationToken)
    {
        if (await accounts.FindByLoginAsync(login, cancellationToken) is not { } account)
        {
            return null;
        }

        var changed = change(account);
        if (changed && voidPassword)
        {
            account.SetPasswordHash(PasswordHasher.Hash(RandomNumberGenerator.GetHexString(64)));
            await tokens.RevokeAsync(account.Id, TokenPurpose.PasswordReset, time.GetUtcNow().UtcDateTime, cancellationToken);
        }

        await accounts.SaveAsync(cancellationToken);
        return new SuspensionResult(account.Id, changed, account.PendingEmail is not null);
    }
}

public sealed record SuspensionResult(Guid AccountId, bool Changed, bool AddressWaits);