namespace Edvaniq.Client.Core;

// The login of a team member at the web host. The host keeps the token, the client only learns whether someone is
// signed in and an opaque key of the account.
public interface IWebSession
{
    // The key of the account signed in, null if nobody is. It only tells two logins apart.
    Task<string?> AccountAsync(CancellationToken cancellationToken = default);

    Task<SignInOutcome> SignInAsync(string name, string password, CancellationToken cancellationToken = default);

    // False if the host could not be reached, the session may then still be there.
    Task<bool> SignOutAsync(CancellationToken cancellationToken = default);
}

public enum SignInResult
{
    SignedIn,

    // Name or password wrong. Which of the two, nobody says.
    WrongCredentials,

    // Too many logins from this client. Title is the host's detail, if it sent one.
    TooManyAttempts,

    // Locked after failed logins, also for unknown names, tells nothing about an account.
    Locked,

    // Right password, address not confirmed yet. Title is the host's sentence if it sent one.
    Unconfirmed,

    // Right password, but a minor's account still waits for approval.
    AwaitingApproval,

    Unavailable,
}

// TraceId of a failed login if the host sent a problem. RetryAfter is never shown as a number.
public sealed record SignInOutcome(SignInResult Result, TimeSpan? RetryAfter = null, string? TraceId = null, string? Title = null);