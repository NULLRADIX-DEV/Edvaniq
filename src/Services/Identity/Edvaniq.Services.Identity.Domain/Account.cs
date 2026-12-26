namespace Edvaniq.Services.Identity.Domain;

// An account (docs/tokens.md). Its id is the sub of every token issued for it, so it never changes. A team account logs
// in with its name, a user account with its email address. Name, address, pseudonym and birth year never leave Identity
// in a token.
public sealed class Account
{
    public const int NameMaxLength = 64;

    public const int PseudonymMaxLength = 32;

    public const int LegalVersionMaxLength = 32;

    // Long enough for any hash format the PasswordHasher may write later.
    public const int PasswordHashMaxLength = 256;

    private Account(AccountKind kind, string? name, string? email, string passwordHash, DateTime createdAt)
    {
        Kind = kind;
        Name = name;
        Email = email;
        PasswordHash = passwordHash;
        CreatedAt = createdAt;
    }

    public Guid Id { get; private set; } = Guid.NewGuid();

    public AccountKind Kind { get; private set; }

    // A team account's login, normalized, see AccountName. Null for a user account.
    public string? Name { get; private set; }

    // A user account's login, normalized, see AccountEmail. Null for a team account.
    public string? Email { get; private set; }

    // The corrected address until its link confirms it, the login stays Email.
    public string? PendingEmail { get; private set; }

    // What the app calls a user (#255). Null for a team account.
    public string? Pseudonym { get; private set; }

    // Only the year, for the age rule (#256). Null for a team account.
    public int? BirthYear { get; private set; }

    // The versions of terms of use and privacy notice the user agreed to at registration, and when (#261). Null for a
    // team account.
    public string? TermsVersion { get; private set; }

    public string? PrivacyVersion { get; private set; }

    public DateTime? ConsentedAt { get; private set; }

    // A team account is always active.
    public AccountStatus Status { get; private set; } = AccountStatus.Active;

    public string PasswordHash { get; private set; }

    // UTC.
    public DateTime CreatedAt { get; private set; }

    // UTC, when the address was confirmed (#250).
    public DateTime? ConfirmedAt { get; private set; }

    // UTC, when the operator let a minor in (#256).
    public DateTime? ApprovedAt { get; private set; }

    // UTC, since when the operator keeps the account shut. Not a Status, that one must survive it.
    public DateTime? SuspendedAt { get; private set; }

    // An unconfirmed account doesn't hold its address, unless it is suspended.
    public bool HoldsEmail => Status != AccountStatus.Unconfirmed || SuspendedAt is not null;

    // An account for automated tests: its tokens carry test_double, and Content analyses its material with the
    // simulated AI. Only the operator's account command sets it.
    public bool UsesTestDouble { get; private set; }

    // Call it only with a name from AccountName.Normalize.
    public static Account Create(string name, string passwordHash, DateTime createdAt) =>
        new(AccountKind.Team, name, null, passwordHash, createdAt);

    // A new user account waits for its address to be confirmed. Call it only with an address from AccountEmail.Normalize.
    public static Account CreateUser(string email, string pseudonym, int birthYear, string passwordHash, DateTime createdAt) =>
        new(AccountKind.User, null, email, passwordHash, createdAt)
        {
            Pseudonym = pseudonym,
            BirthYear = birthYear,
            Status = AccountStatus.Unconfirmed,
        };

    public void SetPasswordHash(string passwordHash) => PasswordHash = passwordHash;

    // The agreement to these versions of the legal texts, kept as proof.
    public void Consent(string termsVersion, string privacyVersion, DateTime now)
    {
        TermsVersion = termsVersion;
        PrivacyVersion = privacyVersion;
        ConsentedAt = now;
    }

    // The address is confirmed (#250). Of age by the year of birth, the account is active, otherwise it waits for the
    // operator's approval (#256): whoever might be a minor counts as one. False if it was confirmed before.
    public bool Confirm(DateTime now)
    {
        if (Status != AccountStatus.Unconfirmed)
        {
            return false;
        }

        ConfirmedAt = now;
        Status = BirthYear is { } year && !AccountProfile.IsMinor(year, now.Year) ? AccountStatus.Active : AccountStatus.AwaitingApproval;
        return true;
    }

    // The operator lets a minor in, after the parents' written consent (#268). Only the date is kept, nothing of the
    // consent. False if the account doesn't wait for it.
    public bool Approve(DateTime now)
    {
        if (Status != AccountStatus.AwaitingApproval)
        {
            return false;
        }

        ApprovedAt = now;
        Status = AccountStatus.Active;
        return true;
    }

    // The operator takes an approval back: the account waits again and can't log in. False if it wasn't approved.
    public bool Revoke()
    {
        if (Status != AccountStatus.Active || ApprovedAt is null)
        {
            return false;
        }

        ApprovedAt = null;
        Status = AccountStatus.AwaitingApproval;
        return true;
    }

    // Null withdraws a waiting change. Only with an address from AccountEmail.Normalize.
    public void RequestEmail(string? email) => PendingEmail = email;

    // The new address proved itself, for an unconfirmed account that is its confirmation too.
    public void TakePendingEmail(DateTime now)
    {
        Email = PendingEmail ?? throw new InvalidOperationException("No new address waits.");
        PendingEmail = null;
        Confirm(now);
    }

    public void CorrectPseudonym(string pseudonym) => Pseudonym = pseudonym;

    // Same age rule as Confirm, an approval by the parents stays good.
    public void CorrectBirthYear(int birthYear, int currentYear)
    {
        BirthYear = birthYear;
        var minor = AccountProfile.IsMinor(birthYear, currentYear);
        Status = Status switch
        {
            AccountStatus.Active when minor && ApprovedAt is null => AccountStatus.AwaitingApproval,
            AccountStatus.AwaitingApproval when !minor => AccountStatus.Active,
            _ => Status,
        };
    }

    // False if it is suspended already, the first date stays.
    public bool Suspend(DateTime now)
    {
        if (SuspendedAt is not null)
        {
            return false;
        }

        SuspendedAt = now;
        return true;
    }

    public bool Unsuspend()
    {
        if (SuspendedAt is null)
        {
            return false;
        }

        SuspendedAt = null;
        return true;
    }

    public void SetTestDouble(bool usesTestDouble) => UsesTestDouble = usesTestDouble;
}

public enum AccountKind
{
    Team,
    User,
}

public enum AccountStatus
{
    Active,

    // The address isn't confirmed yet (#250).
    Unconfirmed,

    // A minor waits for the operator's approval (#256).
    AwaitingApproval,
}