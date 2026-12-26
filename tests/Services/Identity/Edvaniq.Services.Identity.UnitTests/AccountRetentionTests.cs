using Edvaniq.Services.Identity.Domain;

namespace Edvaniq.Services.Identity.UnitTests;

// #1280: the days on which an account nobody lets in or uses gets its notice and goes.
public sealed class AccountRetentionTests
{
    private static readonly DateTime Start = new(2026, 3, 10, 23, 30, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData("2026-04-09T23:59:00Z", false)]
    [InlineData("2026-04-10T00:00:00Z", true)]
    public void WaitingForApproval_GoesAfter30FullDays(string now, bool due) =>
        Assert.Equal(due, AccountRetention.DeletionDue(User(birthYear: 2012), At(now)));

    [Fact]
    public void NeverApproved_GetsNoNotice() =>
        Assert.Null(AccountRetention.NoticeDue(User(birthYear: 2012), Start.AddYears(5)));

    // Confirmed years ago, the wait begins with the revoked approval and needs its mail
    [Theory]
    [InlineData(0, 31)]
    [InlineData(10, 40)]
    public void RevokedApproval_GoesAfterItsMail(int sentAfter, int goesAfter)
    {
        var account = User(birthYear: 2012);
        var later = Start.AddYears(2);
        account.Approve(Start);
        account.Revoke(later);

        Assert.Equal(MailKind.ApprovalRevoked, AccountRetention.NoticeDue(account, later));
        Assert.False(AccountRetention.DeletionDue(account, later.AddYears(1)));
        var sentAt = later.AddDays(sentAfter);
        account.DeletionNoticeSent(sentAt);

        Assert.Null(AccountRetention.NoticeDue(account, sentAt));
        Assert.False(AccountRetention.DeletionDue(account, later.AddDays(goesAfter - 1)));
        Assert.True(AccountRetention.DeletionDue(account, later.AddDays(goesAfter)));
        Assert.Equal(AccountRetention.DayOf(later.AddDays(goesAfter)), AccountRetention.DeletedFrom(account, sentAt));
    }

    [Fact]
    public void ApprovedAgain_Stays()
    {
        var account = User(birthYear: 2012);
        account.Approve(Start);
        account.Revoke(Start);
        account.DeletionNoticeSent(Start);
        account.Approve(Start.AddDays(20));

        Assert.Null(account.ApprovalRevokedAt);
        Assert.False(AccountRetention.DeletionDue(account, Start.AddDays(31)));
    }

    // Three refused mails over 30 days, and the last one no older than yesterday
    [Theory]
    [InlineData("2027-02-10,2027-03-01,2027-06-10", "2027-06-10T08:00:00Z", true)]
    [InlineData("2027-02-10,2027-03-01,2027-06-10", "2027-06-12T08:00:00Z", false)]
    [InlineData("2027-02-10,2027-03-01,2027-06-09", "2027-06-09T23:00:00Z", false)]
    [InlineData("2027-02-10,2027-06-10", "2027-06-10T08:00:00Z", false)]
    [InlineData("2027-06-01,2027-06-02,2027-06-10", "2027-06-10T08:00:00Z", false)]
    [InlineData("2027-02-10,2027-02-10,2027-06-10", "2027-06-10T08:00:00Z", false)]
    public void UnreachableAddress_GoesAfter15Months(string refused, string now, bool due)
    {
        var account = User();
        foreach (var day in refused.Split(','))
        {
            account.DeletionNoticeRefused(At(day + "T07:00:00Z"));
        }

        Assert.Equal(due, AccountRetention.DeletionDue(account, At(now)));
    }

    [Fact]
    public void RevokedAndUnreachable_NeedsNo15Months()
    {
        var account = User(birthYear: 2012);
        account.Approve(Start);
        account.Revoke(Start);
        foreach (var day in new[] { 0, 10, 31 })
        {
            Assert.False(AccountRetention.DeletionDue(account, Start.AddDays(day)));
            account.DeletionNoticeRefused(Start.AddDays(day));
        }

        Assert.True(AccountRetention.DeletionDue(account, Start.AddDays(31)));
    }

    // Refusals from before a login start over
    [Fact]
    public void RefusalsFromBeforeTheLastUse_DoNotCount()
    {
        var account = User(birthYear: 2012);
        account.Approve(Start);
        account.DeletionNoticeRefused(Start.AddMonths(11));
        account.DeletionNoticeRefused(Start.AddMonths(12));
        account.Revoke(Start.AddMonths(13));
        account.Approve(Start.AddMonths(13));
        account.DeletionNoticeRefused(Start.AddMonths(29));

        Assert.Equal(1, account.NoticeRefusals);
        Assert.False(AccountRetention.DeletionDue(account, Start.AddMonths(29)));
    }

    [Theory]
    [InlineData("2027-02-09T23:59:00Z", false)]
    [InlineData("2027-02-10T00:00:00Z", true)]
    public void Notice_IsDueAfter11Months(string now, bool due) =>
        Assert.Equal(due ? MailKind.DeletionNotice : null, AccountRetention.NoticeDue(User(), At(now)));

    [Fact]
    public void WithoutANotice_NothingIsDeleted() =>
        Assert.False(AccountRetention.DeletionDue(User(), Start.AddYears(5)));

    // The later of 12 months and 30 days after the notice, the same day the mail names
    [Theory]
    [InlineData("2027-02-10T08:00:00Z", "2027-03-12T07:59:00Z", "2027-03-12T08:00:00Z", "2027-03-12")]
    [InlineData("2027-06-01T08:00:00Z", "2027-07-01T07:59:00Z", "2027-07-01T08:00:00Z", "2027-07-01")]
    public void Unused_GoesOnTheDayTheMailNames(string noticed, string before, string from, string named)
    {
        var account = User();
        account.DeletionNoticeSent(At(noticed));

        Assert.Null(AccountRetention.NoticeDue(account, At(before)));
        Assert.False(AccountRetention.DeletionDue(account, At(before)));
        Assert.True(AccountRetention.DeletionDue(account, At(from)));
        Assert.Equal(named, $"{AccountRetention.DeletedFrom(account, At(noticed)):yyyy-MM-dd}");
    }

    [Fact]
    public void DeletedFrom_IsNeverBefore12Months() =>
        Assert.Equal(new DateOnly(2027, 3, 10), AccountRetention.DeletedFrom(User(), At("2027-02-01T00:00:00Z")));

    [Fact]
    public void NoticeFromBeforeTheLastUse_DoesNotCount()
    {
        var account = User(birthYear: 2012);
        account.Approve(Start);
        account.DeletionNoticeSent(Start.AddMonths(11));
        account.Revoke(Start.AddMonths(11));
        account.Approve(Start.AddMonths(11));

        Assert.False(AccountRetention.DeletionDue(account, Start.AddMonths(24)));
        Assert.Equal(MailKind.DeletionNotice, AccountRetention.NoticeDue(account, Start.AddMonths(24)));
    }

    // #1278: a corrected year can shut an account that was active for years
    [Fact]
    public void CorrectedToAMinor_GoesOnlyAfterItsMail()
    {
        var account = User();
        var later = Start.AddYears(2);
        account.CorrectBirthYear(later.Year - 14, later);

        Assert.Equal((AccountStatus.AwaitingApproval, (DateTime?)later), (account.Status, account.ApprovalRevokedAt));
        Assert.Equal(AccountRetention.DayOf(later), account.UnusedSince);
        Assert.Equal(MailKind.ApprovalRevoked, AccountRetention.NoticeDue(account, later));
        Assert.False(AccountRetention.DeletionDue(account, later.AddYears(1)));

        account.DeletionNoticeSent(later);
        Assert.False(AccountRetention.DeletionDue(account, later.AddDays(30)));
        Assert.True(AccountRetention.DeletionDue(account, later.AddDays(31)));
    }

    [Fact]
    public void CorrectedToAnAdult_StartsOver()
    {
        var account = User();
        var later = Start.AddYears(2);
        account.CorrectBirthYear(later.Year - 14, later);
        account.DeletionNoticeSent(later);
        account.CorrectBirthYear(1990, later.AddDays(20));

        Assert.Equal((AccountStatus.Active, (DateTime?)null), (account.Status, account.ApprovalRevokedAt));
        Assert.Equal(AccountRetention.DayOf(later.AddDays(20)), account.UnusedSince);
        Assert.False(AccountRetention.DeletionDue(account, later.AddDays(31)));
    }

    // The new address has heard nothing yet
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NewAddress_NeedsItsOwnNotice(bool revoked)
    {
        var account = User(birthYear: 2012);
        account.Approve(Start);
        var noticed = Start.AddMonths(11);
        if (revoked)
        {
            account.Revoke(noticed);
        }

        account.DeletionNoticeSent(noticed);
        account.DeletionNoticeRefused(noticed.AddDays(1));
        account.RequestEmail("new@example.org");
        account.TakePendingEmail(noticed.AddDays(20));

        Assert.Equal(((DateTime?)null, 0), (account.DeletionNoticeAt, account.NoticeRefusals));
        Assert.False(AccountRetention.DeletionDue(account, noticed.AddYears(1)));
        Assert.Equal(revoked ? MailKind.ApprovalRevoked : null, AccountRetention.NoticeDue(account, noticed.AddDays(20)));
    }

    // #1279: neither notice nor deletion while it is shut, whatever was due before
    [Theory]
    [InlineData(1990, false)]
    [InlineData(2012, false)]
    [InlineData(2012, true)]
    public void SuspendedAccount_Stays_AndStartsOverAfterwards(int birthYear, bool revoked)
    {
        var account = User(birthYear);
        if (revoked)
        {
            account.Approve(Start);
            account.Revoke(Start);
        }

        var noticed = Start.AddMonths(11);
        account.DeletionNoticeSent(noticed);
        var opened = Start.AddYears(2);
        Assert.True(AccountRetention.DeletionDue(account, opened));

        account.Suspend(noticed);
        Assert.False(AccountRetention.DeletionDue(account, opened));
        Assert.Null(AccountRetention.NoticeDue(account, opened));

        account.Unsuspend(opened);
        Assert.Equal((AccountRetention.DayOf(opened), (DateTime?)null), (account.UnusedSince!.Value, account.DeletionNoticeAt));
        Assert.False(AccountRetention.DeletionDue(account, opened.AddDays(30)));
        Assert.Equal(birthYear == 2012 && !revoked, AccountRetention.DeletionDue(account, opened.AddDays(31)));
    }

    [Fact]
    public void TeamAccount_NeverGoes()
    {
        var team = Account.Create("ben", "hash", Start);
        team.Suspend(Start);
        team.Unsuspend(Start);

        Assert.Null(team.UnusedSince);
        Assert.Null(AccountRetention.NoticeDue(team, Start.AddYears(5)));
        Assert.False(AccountRetention.DeletionDue(team, Start.AddYears(5)));
    }

    private static Account User(int birthYear = 1990)
    {
        var account = Account.CreateUser("lena@example.org", "Lena", birthYear, "hash", Start.AddDays(-2));
        account.Confirm(Start);
        return account;
    }

    private static DateTime At(string utc) => DateTimeOffset.Parse(utc, System.Globalization.CultureInfo.InvariantCulture).UtcDateTime;
}