using Edvaniq.Services.Identity.Domain;

namespace Edvaniq.Services.Identity.Application;

// What counts the wrong passwords of a login (#252). The change of a password asks it too, so a stolen session can't
// try passwords here instead of at the login.
public interface ILoginAttempts
{
    // True and the wait while the login is locked.
    bool IsLocked(string? login, out TimeSpan retryAfter);

    void Failed(string? login);
}

// A logged-in account sets a new password (#254). The account comes from the token, never from the request. Neither
// password nor hash is ever logged or returned.
public sealed class PasswordChange(IAccounts accounts, ILoginAttempts attempts, IAccountTokens tokens, TimeProvider time)
{
    public const string CurrentInvalidCode = "current_password_invalid";

    public const string CurrentInvalidTitle = "Dein aktuelles Passwort stimmt nicht.";

    public const string CurrentMissingTitle = "Gib dein aktuelles Passwort ein.";

    public async Task<PasswordChangeResult> ChangeAsync(
        Guid accountId, string? currentPassword, string? newPassword, CancellationToken cancellationToken)
    {
        var account = await accounts.FindByIdAsync(accountId, cancellationToken);
        if (account is null)
        {
            return new PasswordChangeResult(PasswordChangeOutcome.AccountNotFound);
        }

        switch (CurrentPassword.Check(account, currentPassword, attempts, out var retryAfter))
        {
            case CurrentPasswordCheck.Missing:
                return new PasswordChangeResult(PasswordChangeOutcome.CurrentInvalid, CurrentMissingTitle);
            case CurrentPasswordCheck.Locked:
                return new PasswordChangeResult(PasswordChangeOutcome.Locked, RetryAfter: retryAfter);
            case CurrentPasswordCheck.Wrong:
                return new PasswordChangeResult(PasswordChangeOutcome.CurrentInvalid, CurrentInvalidTitle);
        }

        if (PasswordPolicy.Violation(newPassword) is { } violation)
        {
            return new PasswordChangeResult(PasswordChangeOutcome.RulesViolated, violation);
        }

        account.SetPasswordHash(PasswordHasher.Hash(newPassword!));
        await tokens.RevokeAsync(account.Id, TokenPurpose.PasswordReset, time.GetUtcNow().UtcDateTime, cancellationToken);
        await accounts.SaveAsync(cancellationToken);
        return new PasswordChangeResult(PasswordChangeOutcome.Changed);
    }
}

// Detail is the sentence for the user, set for the two refusals of the request.
public sealed record PasswordChangeResult(PasswordChangeOutcome Outcome, string? Detail = null, TimeSpan RetryAfter = default);

public enum PasswordChangeOutcome
{
    Changed,

    AccountNotFound,

    // The login of the account is locked after too many wrong passwords.
    Locked,

    CurrentInvalid,

    RulesViolated,
}