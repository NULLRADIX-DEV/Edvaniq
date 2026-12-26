using Edvaniq.BuildingBlocks.Application;
using Edvaniq.BuildingBlocks.Contracts;
using Edvaniq.Services.Identity.Application;
using Edvaniq.Services.Identity.Contracts;
using Edvaniq.Services.Identity.Domain;

namespace Edvaniq.Services.Identity.UnitTests;

public sealed class AccountDeletionTests
{
    private const string Current = "the current password";

    private readonly InMemoryAccounts accounts = new();
    private readonly Attempts attempts = new();
    private readonly Outbox outbox = new();
    private readonly Operations operations = new();
    private readonly AccountDeletion deletion;

    public AccountDeletionTests() => deletion = new AccountDeletion(accounts, outbox, attempts, operations);

    [Fact]
    public async Task RightPassword_RemovesTheAccount_AndSendsUserDeleted()
    {
        var account = AddUser();

        var result = await DeleteAsync(account.Id, Current);

        Assert.Equal(AccountDeletionOutcome.Deleted, result.Outcome);
        Assert.Empty(accounts.All);
        Assert.Equal([new UserDeleted(account.Id.ToString("D"))], outbox.Events);
        Assert.Equal([(account.Id, DeletionTrigger.User)], operations.Started);
    }

    [Fact]
    public async Task ByAddress_IsTheOperators()
    {
        var account = AddUser();

        Assert.True(await deletion.DeleteAsync("anna@example.org", TestContext.Current.CancellationToken));

        Assert.Equal([(account.Id, DeletionTrigger.Operator)], operations.Started);
    }

    [Theory]
    [InlineData(DeletionTrigger.Operator)]
    [InlineData(DeletionTrigger.Retention)]
    public async Task ById_KeepsItsTrigger(DeletionTrigger trigger)
    {
        var account = AddUser();

        Assert.True(await deletion.DeleteAsync(account.Id, trigger, TestContext.Current.CancellationToken));

        Assert.Equal([(account.Id, trigger)], operations.Started);
    }

    [Fact]
    public async Task WrongPassword_KeepsTheAccount_AndCountsAtTheLogin()
    {
        var account = AddUser();

        var result = await DeleteAsync(account.Id, "a wrong password");

        Assert.Equal((AccountDeletionOutcome.CurrentInvalid, "Dein aktuelles Passwort stimmt nicht."), (result.Outcome, result.Detail));
        Assert.Equal(["anna@example.org"], attempts.Failures);
        AssertKept();
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    public async Task MissingPassword_KeepsTheAccount_AndDoesNotCount(string? password)
    {
        var account = AddUser();

        var result = await DeleteAsync(account.Id, password);

        Assert.Equal(
            (AccountDeletionOutcome.CurrentInvalid, "Gib dein Passwort ein, um dein Konto zu löschen."), (result.Outcome, result.Detail));
        Assert.Empty(attempts.Failures);
        AssertKept();
    }

    [Theory]
    [InlineData(Current)]
    [InlineData("a wrong password")]
    public async Task LockedLogin_KeepsTheAccount_AlsoForTheRightPassword(string password)
    {
        var account = AddUser();
        attempts.LockedFor = TimeSpan.FromMinutes(7);

        var result = await DeleteAsync(account.Id, password);

        Assert.Equal((AccountDeletionOutcome.Locked, TimeSpan.FromMinutes(7)), (result.Outcome, result.RetryAfter));
        Assert.Empty(attempts.Failures);
        AssertKept();
    }

    [Theory]
    [InlineData(Current)]
    [InlineData("a wrong password")]
    [InlineData(null)]
    public async Task TeamAccount_IsKept_AndNothingCounts(string? password)
    {
        var account = Account.Create("ben", PasswordHasher.Hash(Current), DateTime.UnixEpoch);
        accounts.Add(account);

        var result = await DeleteAsync(account.Id, password);

        Assert.Equal(AccountDeletionOutcome.TeamAccount, result.Outcome);
        Assert.Empty(attempts.Failures);
        AssertKept();
    }

    [Fact]
    public async Task AccountAlreadyGone_IsDeleted_AndSendsNothing()
    {
        var result = await DeleteAsync(Guid.NewGuid(), null);

        Assert.Equal(AccountDeletionOutcome.Deleted, result.Outcome);
        Assert.Empty(outbox.Events);
    }

    private void AssertKept()
    {
        Assert.Single(accounts.All);
        Assert.Empty(outbox.Events);
        Assert.Empty(operations.Started);
    }

    private Task<AccountDeletionResult> DeleteAsync(Guid id, string? password) =>
        deletion.DeleteOwnAsync(id, password, TestContext.Current.CancellationToken);

    private Account AddUser()
    {
        var account = Account.CreateUser("anna@example.org", "Anna", 2001, PasswordHasher.Hash(Current), DateTime.UnixEpoch);
        accounts.Add(account);
        return account;
    }

    private sealed class Outbox : IEventOutbox
    {
        public List<IIntegrationEvent> Events { get; } = [];

        public void Add(IIntegrationEvent integrationEvent) => Events.Add(integrationEvent);
    }

    private sealed class Operations : IDeletionOperations
    {
        public List<(Guid Account, DeletionTrigger Trigger)> Started { get; } = [];

        public void Start(Guid accountId, DeletionTrigger trigger) => Started.Add((accountId, trigger));

        public IReadOnlyList<DeletionOperation> List() => [];
    }

    private sealed class Attempts : ILoginAttempts
    {
        public List<string?> Failures { get; } = [];

        public TimeSpan? LockedFor { get; set; }

        public bool IsLocked(string? login, out TimeSpan retryAfter)
        {
            retryAfter = LockedFor ?? TimeSpan.Zero;
            return LockedFor is not null;
        }

        public void Failed(string? login) => Failures.Add(login);
    }
}