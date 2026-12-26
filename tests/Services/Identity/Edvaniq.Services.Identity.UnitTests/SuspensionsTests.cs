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

    private readonly RevokingTokens tokens = new();

    private readonly TestTime time = new();

    private readonly Suspensions suspensions;

    private readonly AccountService service;

    public SuspensionsTests()
    {
        suspensions = new Suspensions(accounts, tokens, time);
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

        await suspensions.UnsuspendAsync(Email, false, Cancel);

        Assert.Equal(before, (await service.AuthenticateAsync(Email, Password, Cancel)).Refusal);
        Assert.Equal((status, null), (account.Status, account.SuspendedAt));
    }

    [Fact]
    public async Task TeamAccount_IsSuspendedByItsName_AndANewPasswordDoesNotOpenIt()
    {
        await service.SetPasswordAsync("ben", Password, Cancel);

        Assert.Equal(SuspensionOutcome.Changed, (await suspensions.SuspendAsync("ben", Cancel))!.Outcome);
        await service.SetPasswordAsync("ben", "another long password", Cancel);

        Assert.Null(await service.LoginAsync("ben", "another long password", Cancel));
    }

    [Fact]
    public async Task VoidedPassword_LetsNobodyIn_AndEndsOpenResetLinks()
    {
        var account = AddUser(AccountStatus.Active);
        await suspensions.SuspendAsync(Email, Cancel);

        await suspensions.UnsuspendAsync(Email, true, Cancel);

        Assert.Null(account.SuspendedAt);
        Assert.Null(await service.LoginAsync(Email, Password, Cancel));
        Assert.Contains((account.Id, TokenPurpose.PasswordReset), tokens.Revoked);
    }

    // Only a change of address started during the suspension survives it.
    [Fact]
    public async Task Suspension_WithdrawsAWaitingAddress_ASecondOneDoesNot()
    {
        var account = AddUser(AccountStatus.Active);
        account.RequestEmail("thief@example.org");

        Assert.Equal(SuspensionOutcome.ChangedAndWithdrawn, (await suspensions.SuspendAsync(Email, Cancel))!.Outcome);
        Assert.Null(account.PendingEmail);
        Assert.Contains((account.Id, TokenPurpose.EmailChange), tokens.Revoked);

        account.RequestEmail("owner@example.org");
        await suspensions.SuspendAsync(Email, Cancel);
        Assert.Equal("owner@example.org", account.PendingEmail);
    }

    // An open account keeps its password, the command answers that it wasn't suspended.
    [Fact]
    public async Task OpenAccount_KeepsItsPassword()
    {
        var account = AddUser(AccountStatus.Active);

        Assert.Equal(SuspensionOutcome.Unchanged, (await suspensions.UnsuspendAsync(Email, true, Cancel))!.Outcome);

        Assert.Equal(account.Id, await service.LoginAsync(Email, Password, Cancel));
        Assert.Empty(tokens.Revoked);
    }

    [Fact]
    public async Task SecondSuspension_KeepsTheFirstDate()
    {
        var account = AddUser(AccountStatus.Active);
        await suspensions.SuspendAsync(Email, Cancel);
        var first = account.SuspendedAt;
        time.Advance(TimeSpan.FromDays(1));

        Assert.Equal(new SuspensionResult(SuspensionOutcome.Unchanged, account.Id), await suspensions.SuspendAsync(Email, Cancel));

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
        Assert.Null(await suspensions.UnsuspendAsync(login, true, Cancel));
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