namespace Edvaniq.Client.Core;

// Confirms a new account's address, the host passes it on without a login.
public interface IAccountConfirmations
{
    // Asks for a new link. The host answers the same whether the address has an account or not.
    Task<ResendOutcome> ResendAsync(string email, CancellationToken cancellationToken = default);
}

public enum ResendResult
{
    Sent,

    // Asked too often from here, never says how long.
    Limited,

    Unavailable,
}

// Note is the host's sentence if usable, MailDelayed means the mail may come late.
public sealed record ResendOutcome(ResendResult Result, bool MailDelayed = false, string? Note = null);