using Edvaniq.Services.Identity.Application;
using Edvaniq.Services.Identity.Domain;
using Edvaniq.Testing;

namespace Edvaniq.Services.Identity.UnitTests;

// #1279: a suspension sits beside the status, so lifting it leaves everything as it was.
public sealed class SuspensionsTests
{
    private const string Password = "a long enough password";

    private const string Email = "lena@example.org";

    private readonly InMemoryAccounts accounts = new();

    private readonly TestTime time = new();

    private readonly Suspensions suspensions;

    private readonly AccountService service;

    public SuspensionsTests()
    {
        suspensions = new Suspensions(accounts, time);
        service = new AccountService(accounts, time);
    }

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(AccountStatus.Active, null)]
    [InlineData(AccountStatus.Unconfirmed, LoginRefusal.Unconfirmed)]
    [InlineData(AccountStatus.AwaitingApproval, LoginRefusal.AwaitingApproval)]
    public async Task SuspendedAccount_LooksLikeAWrongPassword_AndIsTheSameAfterwards(AccountStatus status, LoginRefusal? before)
    {
        var account = AddUser(status);

        await suspensions.SuspendAsync($" {Email.ToUpperInvariant()} ", Cancel);

        Assert.Equal(new LoginResult(null, LoginRefusal.InvalidCredentials), await service.AuthenticateAsync(Email, Password, Cancel));
        Assert.Equal(status, account.Status);

        await suspensions.UnsuspendAsync(Email, Cancel);

        Assert.Equal(before, (await service.AuthenticateAsync(Email, Password, Cancel)).Refusal);
        Assert.Equal((status, null), (account.Status, account.SuspendedAt));
    }

    [Fact]
    public async Task TeamAccount_IsSuspendedByItsName_AndANewPasswordDoesNotOpenIt()
    {
        await service.SetPasswordAsync("ben", Password, Cancel);

        Assert.True((await suspensions.SuspendAsync("ben", Cancel))!.Changed);
        await service.SetPasswordAsync("ben", "another long password", Cancel);

        Assert.Null(await service.LoginAsync("ben", "another long password", Cancel));
    }

    [Fact]
    public async Task SecondSuspension_KeepsTheFirstDate()
    {
        var account = AddUser(AccountStatus.Active);
        await suspensions.SuspendAsync(Email, Cancel);
        var first = account.SuspendedAt;
        time.Advance(TimeSpan.FromDays(1));

        Assert.Equal(new SuspensionResult(account.Id, false), await suspensions.SuspendAsync(Email, Cancel));

        Assert.NotNull(first);
        Assert.Equal(first, account.SuspendedAt);
    }

    [Theory]
    [InlineData("nobody@example.org")]
    [InlineData("nobody")]
    [InlineData("not a name")]
    [InlineData(null)]
    public async Task UnknownLogin_IsNull(string? login)
    {
        Assert.Null(await suspensions.SuspendAsync(login, Cancel));
        Assert.Null(await suspensions.UnsuspendAsync(login, Cancel));
    }

    private Account AddUser(AccountStatus status)
    {
        var now = time.GetUtcNow().UtcDateTime;
        var account = Account.CreateUser(
            Email, "Lernfuchs", status == AccountStatus.AwaitingApproval ? now.Year - 12 : 2000, PasswordHasher.Hash(Password), now);
        if (status != AccountStatus.Unconfirmed)
        {
            account.Confirm(now);
        }

        accounts.Add(account);
        return account;
    }
}