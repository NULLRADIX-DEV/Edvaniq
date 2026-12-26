using System.Globalization;

using Edvaniq.Services.Identity.Domain;

namespace Edvaniq.Services.Identity.Application;

public interface IMailOutbox
{
    void Add(OutgoingMail mail);

    // Whether a mail of this kind waits for the account.
    Task<bool> AnyWaitingForAsync(Guid accountId, MailKind kind, CancellationToken cancellationToken);

    // Creation times of the account's mails since then, newest first, without deletion notices
    Task<IReadOnlyList<DateTime>> AskedSinceAsync(Guid accountId, DateTime since, CancellationToken cancellationToken);

    // Whether a mail waits since then, without deletion notices as one dead address says nothing
    Task<bool> AnyWaitingSinceAsync(DateTime before, CancellationToken cancellationToken);
}

public interface IAccountTokens
{
    void Add(AccountToken token);

    Task<AccountToken?> FindByHashAsync(string hash, CancellationToken cancellationToken);

    // Marks the token with this hash used, if it has the purpose and is neither used nor expired, in one statement: of
    // two uses at once only one gets it. Returns its account, null if it was no such token.
    Task<Guid?> TryUseAsync(string hash, TokenPurpose purpose, DateTime now, CancellationToken cancellationToken);

    // Of the account and purpose, made since then, newest first.
    Task<IReadOnlyList<AccountToken>> SinceAsync(Guid accountId, TokenPurpose purpose, DateTime since, CancellationToken cancellationToken);

    // Marks every open token of the account and purpose used, saved with the caller's next save.
    Task RevokeAsync(Guid accountId, TokenPurpose purpose, DateTime now, CancellationToken cancellationToken);
}

// The pages of the web app a mail links to, under its public HTTPS address (Mail:PublicBaseUrl). A token goes into the
// fragment: the browser never sends it to a server, so it ends up in no access log and no Referer.
public sealed class MailLinks(Uri publicBase)
{
    public string Login => new Uri(publicBase, "login").ToString();

    public string Confirmation(string token) => new Uri(publicBase, "konto/bestaetigen").ToString() + "#t=" + Uri.EscapeDataString(token);

    public string PasswordReset(string token) => new Uri(publicBase, "konto/passwort-neu").ToString() + "#t=" + Uri.EscapeDataString(token);
}

// The text of a mail, written when it is sent.
public sealed record MailContent(string Subject, string Body);

// The system mails of Identity (#248): short German plain text a young person understands, no HTML, no images and no
// link but the ones to the app, so nothing tracks who opens them. No pseudonym either: it is the user's own text and
// would let anyone put a line of their choice into a mail from Edvaniq. Asking for a mail puts it into the outbox in the
// save of the caller, the text and the token of its link come only when it is sent (MailDispatcher).
public sealed class SystemMails(IMailOutbox outbox, TimeProvider time)
{
    // Limits per account for mails anyone can set off (#267)
    public const int PerAccountPerDay = 5;

    public static readonly TimeSpan PerAccountPause = TimeSpan.FromMinutes(1);

    // A mail that waits longer than this tells the user it may come late.
    public static readonly TimeSpan DelayedAfter = TimeSpan.FromMinutes(5);

    private const string Signature = "Dein Edvaniq-Team";

    public void Confirmation(Account account) => Add(account, MailKind.Confirmation);

    public void AlreadyRegistered(Account account) => Add(account, MailKind.AlreadyRegistered);

    public void PasswordReset(Account account) => Add(account, MailKind.PasswordReset);

    // Set off by the operator only, no limit applies.
    public void EmailChange(Account account) => Add(account, MailKind.EmailChange);

    public void EmailChangeNotice(Account account) => Add(account, MailKind.EmailChangeNotice);

    // Kind is what AccountRetention.NoticeDue gives
    public void DeletionNotice(Account account, MailKind kind) => Add(account, kind);

    // Queues within the limits (#267), same queries without an account (#265), call with the row locked
    public async Task<bool> TryAsync(Account? account, MailKind kind, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow().UtcDateTime;
        var asked = await outbox.AskedSinceAsync(account?.Id ?? Guid.Empty, now - TimeSpan.FromDays(1), cancellationToken);
        if (account is null || asked.Count >= PerAccountPerDay || asked.Count > 0 && now - asked[0] < PerAccountPause)
        {
            return false;
        }

        Add(account, kind);
        return true;
    }

    // True if mails wait longer than they should: the user hears that theirs may come late.
    public Task<bool> DelayedAsync(CancellationToken cancellationToken) =>
        outbox.AnyWaitingSinceAsync(time.GetUtcNow().UtcDateTime - DelayedAfter, cancellationToken);

    // The purpose of the token a mail of this kind carries, null for one without a link to a token.
    public static TokenPurpose? TokenOf(MailKind kind) => kind switch
    {
        MailKind.Confirmation => TokenPurpose.Confirmation,
        MailKind.PasswordReset => TokenPurpose.PasswordReset,
        MailKind.EmailChange => TokenPurpose.EmailChange,
        _ => null,
    };

    // The text of a mail of this kind, a link needs its token and a deletion notice its day
    public static MailContent Write(MailKind kind, MailLinks links, string? token, DateOnly? deletedFrom = null) => kind switch
    {
        MailKind.Confirmation => new("Bestätige deine E-Mail-Adresse", Text($"""
            Hallo,

            du hast dich bei Edvaniq registriert. Bestätige deine E-Mail-Adresse mit diesem Link:

            {links.Confirmation(token!)}

            Der Link gilt 24 Stunden. Danach kannst du in der App einen neuen anfordern.

            Du hast dich nicht registriert? Dann musst du nichts tun. Ohne Bestätigung wird das Konto nach 7 Tagen gelöscht.
            """)),
        MailKind.AlreadyRegistered => new("Du hast schon ein Konto", Text($"""
            Hallo,

            jemand wollte mit dieser E-Mail-Adresse ein neues Konto bei Edvaniq anlegen. Du hast aber schon eins. Hier meldest du dich an:

            {links.Login}

            Das warst nicht du? Dann musst du nichts tun, an deinem Konto hat sich nichts geändert.
            """)),
        MailKind.EmailChange => new("Bestätige deine neue E-Mail-Adresse", Text($"""
            Hallo,

            für dein Konto bei Edvaniq soll ab jetzt diese E-Mail-Adresse gelten. Bestätige sie mit diesem Link:

            {links.Confirmation(token!)}

            Der Link gilt 24 Stunden. Bis dahin meldest du dich mit deiner alten Adresse an.

            Du hast das nicht gewollt? Dann musst du nichts tun, ohne Bestätigung ändert sich nichts.
            """)),
        MailKind.EmailChangeNotice => new("Deine E-Mail-Adresse soll geändert werden", Text("""
            Hallo,

            für dein Konto bei Edvaniq wurde eine neue E-Mail-Adresse angefragt. Sie gilt, sobald sie bestätigt ist. Danach meldest du dich nur noch mit der neuen Adresse an.

            Du hast das nicht gewollt? Dann melde dich gleich beim Edvaniq-Team.
            """)),
        MailKind.DeletionNotice => new("Dein Edvaniq-Konto wird bald gelöscht", Text($"""
            Hallo,

            du hast dich schon lange nicht mehr bei Edvaniq angemeldet. Konten, die niemand mehr benutzt, löschen wir. Deins löschen wir frühestens am {deletedFrom!.Value.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture)}, mit allem, was du darin gespeichert hast.

            Du willst es behalten? Dann melde dich vorher einmal an:

            {links.Login}

            Du brauchst es nicht mehr? Dann musst du nichts tun.
            """)),
        MailKind.ApprovalRevoked => new("Dein Edvaniq-Konto ist gesperrt", Text($"""
            Hallo,

            für dein Konto bei Edvaniq fehlt die Erlaubnis deiner Eltern. Du kannst dich deshalb nicht mehr anmelden.

            Am {deletedFrom!.Value.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture)} löschen wir das Konto mit allem, was du darin gespeichert hast.

            Ist das ein Irrtum? Dann melde dich vorher mit deinen Eltern beim Edvaniq-Team.
            """)),
        _ => new("Neues Passwort für Edvaniq", Text($"""
            Hallo,

            mit diesem Link legst du ein neues Passwort fest:

            {links.PasswordReset(token!)}

            Der Link gilt eine Stunde.

            Du wolltest kein neues Passwort? Dann musst du nichts tun, dein altes gilt weiter.
            """)),
    };

    private static string Text(string body) => (body + "\n\n" + Signature).ReplaceLineEndings("\n");

    private void Add(Account account, MailKind kind) => outbox.Add(OutgoingMail.For(account, kind, time.GetUtcNow().UtcDateTime));
}