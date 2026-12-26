using Edvaniq.Services.Identity.Domain;

namespace Edvaniq.Services.Identity.Application;

// The operator shuts any account and opens it again, the effects are in docs/tokens.md.
public sealed class Suspensions(IAccounts accounts, TimeProvider time)
{
    public Task<SuspensionResult?> SuspendAsync(string? login, CancellationToken cancellationToken) =>
        ChangeAsync(login, account => account.Suspend(time.GetUtcNow().UtcDateTime), cancellationToken);

    public Task<SuspensionResult?> UnsuspendAsync(string? login, CancellationToken cancellationToken) =>
        ChangeAsync(login, account => account.Unsuspend(), cancellationToken);

    // Null without such an account.
    private async Task<SuspensionResult?> ChangeAsync(string? login, Func<Account, bool> change, CancellationToken cancellationToken)
    {
        if (await accounts.FindByLoginAsync(login, cancellationToken) is not { } account)
        {
            return null;
        }

        var changed = change(account);
        await accounts.SaveAsync(cancellationToken);
        return new SuspensionResult(account.Id, changed);
    }
}

public sealed record SuspensionResult(Guid AccountId, bool Changed);