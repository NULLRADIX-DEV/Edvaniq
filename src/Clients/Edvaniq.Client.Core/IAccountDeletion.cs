namespace Edvaniq.Client.Core;

// The signed-in user deletes the own account, the session names it and the password confirms it.
public interface IAccountDeletion
{
    // No cancel on purpose, a request that is out may already have deleted the account.
    Task<AccountDeletionOutcome> DeleteAsync(string currentPassword);
}

// Message is a sentence for the user, only if the server sent one.
public sealed record AccountDeletionOutcome(AccountDeletionResult Result, string? Message = null, string? TraceId = null);

public enum AccountDeletionResult
{
    Deleted,

    // Identity said no, the account is still there.
    PasswordInvalid,
    TeamAccount,
    Locked,

    // Something in front of Identity said no, this call deleted nothing.
    Refused,
    SignedOut,

    // No answer that settles it, the account may be gone or not.
    Unknown,
}