namespace Edvaniq.Services.Identity.Domain;

// How long an account stays that nobody lets in or uses (#1280), see docs/tokens.md
public static class AccountRetention
{
    public const int ApprovalDays = 30;

    public const int UnusedMonths = 12;

    // A month early, the notice needs its 30 days
    public const int NoticeAfterMonths = 11;

    public const int NoticeDays = 30;

    // Without a notice, when the address refuses every mail
    public const int UnreachableMonths = 15;

    public const int RefusedMails = 3;

    public static DateOnly DayOf(DateTime utc) => DateOnly.FromDateTime(utc);

    // The mail that has to go out now before the account can be deleted
    public static MailKind? NoticeDue(Account account, DateTime now) =>
        NoticeFrom(account) is { } from && from <= now && NoticeSentAt(account) is null
            ? account.Status == AccountStatus.Active ? MailKind.DeletionNotice : MailKind.ApprovalRevoked
            : null;

    public static bool DeletionDue(Account account, DateTime now) =>
        account is { Kind: AccountKind.User, Status: not AccountStatus.Unconfirmed, SuspendedAt: null, UnusedSince: { } since }
        && FirstDay(account, since) <= DayOf(now)
        && (account is { Status: AccountStatus.AwaitingApproval, ApprovalRevokedAt: null }
            || NoticeSentAt(account)?.AddDays(NoticeDays) <= now
            || Unreachable(account, since, now));

    // The first day an account can go when its notice is sent now
    public static DateOnly DeletedFrom(Account account, DateTime noticeSentAt)
    {
        var first = FirstDay(account, account.UnusedSince!.Value);
        var noticed = DayOf(noticeSentAt.AddDays(NoticeDays));
        return first > noticed ? first : noticed;
    }

    // From when a notice counts, null for an account that gets none
    internal static DateTime? NoticeFrom(Account account) => account switch
    {
        { SuspendedAt: not null } => null,
        { Kind: AccountKind.User, Status: AccountStatus.Active, UnusedSince: { } since } =>
            since.AddMonths(NoticeAfterMonths).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc),
        { Kind: AccountKind.User, Status: AccountStatus.AwaitingApproval, ApprovalRevokedAt: { } revokedAt } => revokedAt,
        _ => null,
    };

    // Only the day is known, one more makes sure the 30 are full
    private static DateOnly FirstDay(Account account, DateOnly since) =>
        account.Status == AccountStatus.Active ? since.AddMonths(UnusedMonths) : since.AddDays(ApprovalDays + 1);

    private static DateTime? NoticeSentAt(Account account) =>
        account.DeletionNoticeAt is { } sentAt && sentAt >= NoticeFrom(account) ? sentAt : null;

    // Refused again and again, the last time just now
    private static bool Unreachable(Account account, DateOnly since, DateTime now) =>
        account is { NoticeRefusedSince: { } first, NoticeRefusedOn: { } last, NoticeRefusals: >= RefusedMails }
        && NoticeFrom(account) is { } from && first >= DayOf(from)
        && first.AddDays(NoticeDays) <= last
        && last.AddDays(1) >= DayOf(now)
        && (account.Status != AccountStatus.Active || since.AddMonths(UnreachableMonths) <= DayOf(now));
}