namespace Edvaniq.Client.Core;

// #263: a new account with an invite code, passed on to Identity without a login.
public interface IRegistration
{
    // The versions of the legal texts a registration has to agree to.
    Task<CallOutcome<LegalVersions>> LegalVersionsAsync(CancellationToken cancellationToken = default);

    // The same answer for every address. Rejected puts Identity's sentence at its field.
    Task<CallOutcome<MailSent>> RegisterAsync(NewAccount account, LegalVersions accepted, CancellationToken cancellationToken = default);
}

public sealed record LegalVersions(string TermsVersion, string PrivacyVersion);

public sealed record NewAccount(string Email, string Password, string InviteCode, string Pseudonym, int BirthYear);

// Note is the host's fixed sentence if usable, MailDelayed means the mail may come late.
public sealed record MailSent(bool MailDelayed = false, string? Note = null);

// The keys of FieldErrors.
public static class RegistrationFields
{
    public const string Email = "email";
    public const string Password = "password";
    public const string InviteCode = "inviteCode";
    public const string Pseudonym = "pseudonym";
    public const string BirthYear = "birthYear";
    public const string Consent = "consent";
}