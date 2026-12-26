using Edvaniq.BuildingBlocks.Application;
using Edvaniq.Services.Identity.Contracts;
using Edvaniq.Services.Identity.Domain;

namespace Edvaniq.Services.Identity.Application;

// Deletes an account and tells every service with user data in the same save (UserDeleted, docs/spec/events.md). The
// login tells the kind apart like at the login: an address (with "@") for a user account, else a team account's name.
// Its mails and links go with it. The user id in the event is the sub of the account's tokens.
public sealed class AccountDeletion(
    IAccounts accounts, IEventOutbox outbox, ILoginAttempts attempts, IDeletionOperations operations)
{
    public const string CurrentMissingTitle = "Gib dein Passwort ein, um dein Konto zu löschen.";

    public const string TeamAccountCode = "team_account";

    public const string TeamAccountTitle = "Dieses Konto verwaltet das Edvaniq-Team. Du kannst es nicht selbst löschen.";

    // The id comes from the token, never from the request.
    public async Task<AccountDeletionResult> DeleteOwnAsync(Guid accountId, string? currentPassword, CancellationToken cancellationToken)
    {
        // Already gone is what the user wanted: a repeat after a lost answer ends the same way.
        var account = await accounts.FindByIdAsync(accountId, cancellationToken);
        if (account is null)
        {
            return new AccountDeletionResult(AccountDeletionOutcome.Deleted);
        }

        // Only the operator's command removes a team account.
        if (account.Kind == AccountKind.Team)
        {
            return new AccountDeletionResult(AccountDeletionOutcome.TeamAccount);
        }

        switch (CurrentPassword.Check(account, currentPassword, attempts, out var retryAfter))
        {
            case CurrentPasswordCheck.Missing:
                return new AccountDeletionResult(AccountDeletionOutcome.CurrentInvalid, CurrentMissingTitle);
            case CurrentPasswordCheck.Locked:
                return new AccountDeletionResult(AccountDeletionOutcome.Locked, RetryAfter: retryAfter);
            case CurrentPasswordCheck.Wrong:
                return new AccountDeletionResult(AccountDeletionOutcome.CurrentInvalid, PasswordChange.CurrentInvalidTitle);
        }

        await RemoveAsync(account, DeletionTrigger.User, cancellationToken);
        return new AccountDeletionResult(AccountDeletionOutcome.Deleted);
    }

    // The operator's command. False if there is no such account, then nothing goes out.
    public async Task<bool> DeleteAsync(string login, CancellationToken cancellationToken)
    {
        var account = await accounts.FindByLoginAsync(login, cancellationToken);
        return account is not null && await RemoveAsync(account, DeletionTrigger.Operator, cancellationToken);
    }

    // By id for the list of deletions after a restore, a team account goes too.
    public async Task<bool> DeleteAsync(Guid accountId, DeletionTrigger trigger, CancellationToken cancellationToken) =>
        await accounts.FindByIdAsync(accountId, cancellationToken) is { } account && await RemoveAsync(account, trigger, cancellationToken);

    // False if another deletion came first, that one sent the event.
    private Task<bool> RemoveAsync(Account account, DeletionTrigger trigger, CancellationToken cancellationToken)
    {
        accounts.Remove(account);
        outbox.Add(new UserDeleted(account.Id.ToString("D")));
        operations.Start(account.Id, trigger);
        return accounts.SaveUnlessGoneAsync(cancellationToken);
    }
}

// Detail is the sentence for the user, set when the password is missing or wrong.
public sealed record AccountDeletionResult(AccountDeletionOutcome Outcome, string? Detail = null, TimeSpan RetryAfter = default);

public enum AccountDeletionOutcome
{
    // Also when the account was gone before.
    Deleted,

    TeamAccount,

    // The login of the account is locked after too many wrong passwords.
    Locked,

    CurrentInvalid,
}