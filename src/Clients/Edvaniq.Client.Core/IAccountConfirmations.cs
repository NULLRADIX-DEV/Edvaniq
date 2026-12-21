namespace Edvaniq.Client.Core;

// Confirms a new account's address, the host passes it on without a login.
public interface IAccountConfirmations
{
    // Asks for a new link. The host answers the same whether the address has an account or not.
    Task<ResendOutcome> ResendAsync(string email, CancellationToken cancellationToken = default);

    // Confirms the address with the token from the mail's link.
    Task<ConfirmOutcome> ConfirmAsync(string token, CancellationToken cancellationToken = default);
}

public enum ConfirmResult
{
    Confirmed,

    Expired,

    // Used already or replaced by a newer link.
    Used,

    Invalid,

    Limited,

    Unavailable,
}

// Title is the host's sentence for a refused link, if it sent a usable one.
public sealed record ConfirmOutcome(ConfirmResult Result, string? Title = null, string? TraceId = null);

public enum ResendResult
{
    Sent,

    // Asked too often from here, never says how long.
    Limited,

    Unavailable,
}

// Note is the host's sentence if usable, MailDelayed means the mail may come late.
public sealed record ResendOutcome(ResendResult Result, bool MailDelayed = false, string? Note = null);