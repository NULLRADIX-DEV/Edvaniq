namespace Edvaniq.Client.Core;

// #264: a forgotten password, reset with the link from a mail. Without a login.
public interface IPasswordReset
{
    // The same answer for every address, the page never learns whether an account exists.
    Task<ResendOutcome> RequestAsync(string email, CancellationToken cancellationToken = default);

    // Sets the new password with the token from the link.
    Task<ResetOutcome> CompleteAsync(string token, string password, CancellationToken cancellationToken = default);
}

public enum ResetResult
{
    Done,

    // The password breaks the rules, the link still holds.
    PasswordRules,

    Expired,

    // Used already or replaced by a newer link.
    Used,

    Invalid,

    Limited,

    Unavailable,
}

// Title is Identity's sentence for a refusal, if it sent a usable one.
public sealed record ResetOutcome(ResetResult Result, string? Title = null, string? TraceId = null);