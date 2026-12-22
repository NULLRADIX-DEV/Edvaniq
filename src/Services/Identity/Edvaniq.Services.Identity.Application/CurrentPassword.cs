using Edvaniq.Services.Identity.Domain;

namespace Edvaniq.Services.Identity.Application;

// Asks a logged-in account for its password again, before a new password or a deletion.
internal static class CurrentPassword
{
    // Shares its count with the login. A locked login refuses the right password too.
    public static CurrentPasswordCheck Check(Account account, string? password, ILoginAttempts attempts, out TimeSpan retryAfter)
    {
        retryAfter = TimeSpan.Zero;

        // No password is no guess, a client sending the wrong field must not lock the login.
        if (string.IsNullOrEmpty(password))
        {
            return CurrentPasswordCheck.Missing;
        }

        var login = account.Kind == AccountKind.User ? account.Email : account.Name;
        if (attempts.IsLocked(login, out retryAfter))
        {
            return CurrentPasswordCheck.Locked;
        }

        // Beyond the limit it can't be the current one, no need to spend a hash on it.
        if (password.Length > PasswordHasher.MaximumLength || !PasswordHasher.Verify(password, account.PasswordHash))
        {
            attempts.Failed(login);
            return CurrentPasswordCheck.Wrong;
        }

        return CurrentPasswordCheck.Right;
    }
}

internal enum CurrentPasswordCheck
{
    Right,
    Missing,
    Locked,
    Wrong,
}