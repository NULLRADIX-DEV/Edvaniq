using Edvaniq.Services.Identity.Domain;

namespace Edvaniq.Services.Identity.UnitTests;

// #1278: what a corrected account looks like, the age rule is the one of the confirmation.
public sealed class AccountCorrectionTests
{
    private const int Now = 2026;

    private const int Adult = 2000;

    private const int Minor = 2012;

    private static readonly DateTime Time = new(Now, 12, 26, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void AdultTurnsOutToBeAMinor_WaitsForApproval()
    {
        var account = Confirmed(Adult);

        account.CorrectBirthYear(Minor, Time);

        Assert.Equal((AccountStatus.AwaitingApproval, (int?)Minor), (account.Status, account.BirthYear));
        Assert.True(account.Approve(Time));
    }

    [Fact]
    public void WaitingMinorTurnsOutToBeAnAdult_IsActive()
    {
        var account = Confirmed(Minor);

        account.CorrectBirthYear(Adult, Time);

        Assert.Equal(AccountStatus.Active, account.Status);
    }

    [Fact]
    public void ApprovedMinor_StaysActive_WithAnotherYear()
    {
        var account = Confirmed(Minor);
        account.Approve(Time);

        account.CorrectBirthYear(Minor + 1, Time);

        Assert.Equal((AccountStatus.Active, (DateTime?)Time), (account.Status, account.ApprovedAt));
    }

    [Theory]
    [InlineData(Adult)]
    [InlineData(Minor)]
    public void UnconfirmedAccount_StaysUnconfirmed(int birthYear)
    {
        var account = New(Adult);

        account.CorrectBirthYear(birthYear, Time);

        Assert.Equal(AccountStatus.Unconfirmed, account.Status);
    }

    [Fact]
    public void NewAddress_CountsOnlyOnceTaken()
    {
        var account = Confirmed(Adult);
        var id = account.Id;

        account.RequestEmail("new@example.org");
        Assert.Equal(("old@example.org", "new@example.org"), (account.Email, account.PendingEmail));

        account.TakePendingEmail(Time.AddDays(1));
        Assert.Equal(("new@example.org", null, id), (account.Email, account.PendingEmail, account.Id));
        Assert.Equal((AccountStatus.Active, (DateTime?)Time), (account.Status, account.ConfirmedAt));
    }

    [Theory]
    [InlineData(Adult, AccountStatus.Active)]
    [InlineData(Minor, AccountStatus.AwaitingApproval)]
    public void NewAddressOfAnUnconfirmedAccount_ConfirmsIt_WithTheAgeRule(int birthYear, AccountStatus status)
    {
        var account = New(birthYear);
        account.RequestEmail("new@example.org");

        account.TakePendingEmail(Time);

        Assert.Equal((status, (DateTime?)Time), (account.Status, account.ConfirmedAt));
    }

    [Fact]
    public void WithoutANewAddress_NothingIsTaken() =>
        Assert.Throws<InvalidOperationException>(() => Confirmed(Adult).TakePendingEmail(Time));

    private static Account New(int birthYear) => Account.CreateUser("old@example.org", "Lernfuchs", birthYear, "hash", Time);

    private static Account Confirmed(int birthYear)
    {
        var account = New(birthYear);
        account.Confirm(Time);
        return account;
    }
}