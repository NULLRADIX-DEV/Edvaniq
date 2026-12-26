using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;

using Edvaniq.BuildingBlocks.Application;
using Edvaniq.BuildingBlocks.Messaging;
using Edvaniq.Services.Identity.Api.Tokens;
using Edvaniq.Services.Identity.Application;
using Edvaniq.Services.Identity.Contracts;
using Edvaniq.Services.Identity.Domain;
using Edvaniq.Services.Identity.Infrastructure;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Services.Identity.IntegrationTests;

// #534: POST /accounts/deletion with a user's token and the password once more.
public sealed class AccountDeletionTests(IdentityDatabase database) : IClassFixture<IdentityDatabase>
{
    private const string Path = "/accounts/deletion";
    private static readonly string Password = Convert.ToBase64String(RandomNumberGenerator.GetBytes(18));

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task RightPassword_DeletesTheAccount_AndEndsTheLogin()
    {
        await using var identity = new IdentityFactory(connectionString: database.ConnectionString);
        var user = await AddUserAsync(identity);
        var token = await LoginTokenAsync(identity, user.Email!);

        using var response = await DeleteAsync(identity, token, Password);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.False(await ExistsAsync(identity, user.Id));
        Assert.Equal(1, await EventsAsync(identity, user.Id));
        Assert.Equal(DeletionTrigger.User, await TriggerAsync(identity, user.Id));
        using var login = await identity.LoginAsync(user.Email!, Password);
        Assert.Equal(HttpStatusCode.BadRequest, login.StatusCode);
        using var client = PasswordChangeTests.ClientWith(identity, token);
        using var profile = await client.GetAsync("/accounts/me", Cancel);
        Assert.Equal(HttpStatusCode.NotFound, profile.StatusCode);
    }

    // The token names the account. Whatever the body says about another one is not read.
    [Fact]
    public async Task Subject_DecidesTheAccount_NotTheBody()
    {
        await using var identity = new IdentityFactory(connectionString: database.ConnectionString);
        var mine = await AddUserAsync(identity);
        var other = await AddUserAsync(identity);
        using var client = PasswordChangeTests.ClientWith(identity, await LoginTokenAsync(identity, mine.Email!));

        using var response = await client.PostAsJsonAsync(
            $"{Path}?id={other.Id}&sub={other.Id}",
            new { currentPassword = Password, id = other.Id, accountId = other.Id, sub = other.Id, email = other.Email },
            Cancel);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.False(await ExistsAsync(identity, mine.Id));
        Assert.True(await ExistsAsync(identity, other.Id));
        Assert.Equal(0, await EventsAsync(identity, other.Id));
        using var login = await identity.LoginAsync(other.Email!, Password);
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
    }

    [Theory]
    [InlineData("a wrong password", "Dein aktuelles Passwort stimmt nicht.")]
    [InlineData("", "Gib dein Passwort ein, um dein Konto zu löschen.")]
    [InlineData(null, "Gib dein Passwort ein, um dein Konto zu löschen.")]
    public async Task WrongOrMissingPassword_KeepsTheAccount(string? password, string title)
    {
        await using var identity = new IdentityFactory(connectionString: database.ConnectionString);
        var user = await AddUserAsync(identity);

        using var response = await DeleteAsync(identity, await LoginTokenAsync(identity, user.Email!), password);

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "current_password_invalid", title);
        Assert.True(await ExistsAsync(identity, user.Id));
        Assert.Equal(0, await EventsAsync(identity, user.Id));
    }

    // One count with the login, a locked one refuses the right password too.
    [Fact]
    public async Task WrongPasswords_LockTheLogin_AndTheDeletion_MissingOnesDoNot()
    {
        await using var identity = new IdentityFactory(connectionString: database.ConnectionString);
        var user = await AddUserAsync(identity);
        var token = await LoginTokenAsync(identity, user.Email!);
        for (var attempt = 0; attempt < LoginLock.MaxFailures; attempt++)
        {
            using var missing = await DeleteAsync(identity, token, null);
        }

        for (var attempt = 0; attempt < LoginLock.MaxFailures; attempt++)
        {
            using var wrong = await DeleteAsync(identity, token, "a wrong password");
            Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
        }

        using var locked = await DeleteAsync(identity, token, Password);
        using var login = await identity.LoginAsync(user.Email!, Password);

        await AssertProblemAsync(
            locked, HttpStatusCode.TooManyRequests, "locked", "Zu viele falsche Passwörter. Warte ein paar Minuten und versuch es dann noch einmal.");
        Assert.Equal(LoginLock.LockedFor, locked.Headers.RetryAfter?.Delta);
        Assert.Equal(HttpStatusCode.TooManyRequests, login.StatusCode);
        Assert.True(await ExistsAsync(identity, user.Id));
    }

    [Fact]
    public async Task TeamAccount_IsForbidden_AndStays()
    {
        await using var identity = new IdentityFactory(connectionString: database.ConnectionString);
        await identity.SetAccountAsync("stays", Password);

        using var response = await DeleteAsync(identity, await LoginTokenAsync(identity, "stays"), Password);

        await AssertProblemAsync(
            response, HttpStatusCode.Forbidden, "team_account", "Dieses Konto verwaltet das Edvaniq-Team. Du kannst es nicht selbst löschen.");
        using var login = await identity.LoginAsync("stays", Password);
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
    }

    [Fact]
    public async Task DeletedTwice_OrAtOnce_SendsOneEvent()
    {
        await using var identity = new IdentityFactory(connectionString: database.ConnectionString);
        var user = await AddUserAsync(identity);
        var token = await LoginTokenAsync(identity, user.Email!);

        var atOnce = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => DeleteAsync(identity, token, Password)));
        using var later = await DeleteAsync(identity, token, Password);

        Assert.All([.. atOnce, later], response => Assert.Equal(HttpStatusCode.NoContent, response.StatusCode));
        Assert.Equal(1, await EventsAsync(identity, user.Id));
    }

    // Both have read the account before either deletes it.
    [Fact]
    public async Task SecondOfTwoDeletions_KeepsNothing_NotEvenItsEvent()
    {
        await using var identity = new IdentityFactory(connectionString: database.ConnectionString);
        var user = await AddUserAsync(identity);
        using var scope = identity.Services.CreateScope();
        var accounts = scope.ServiceProvider.GetRequiredService<IAccounts>();
        var late = (await accounts.FindByIdAsync(user.Id, Cancel))!;
        using var first = await DeleteAsync(identity, await LoginTokenAsync(identity, user.Email!), Password);

        accounts.Remove(late);
        scope.ServiceProvider.GetRequiredService<IEventOutbox>().Add(new UserDeleted(user.Id.ToString("D")));
        var saved = await accounts.SaveUnlessGoneAsync(Cancel);

        Assert.Equal(HttpStatusCode.NoContent, first.StatusCode);
        Assert.False(saved);
        Assert.Equal(1, await EventsAsync(identity, user.Id));
    }

    // Only the event and the still open deletion may name the account's id.
    [Fact]
    public async Task NothingOfTheAccount_IsLeft_InAnyTable()
    {
        await using var identity = new IdentityFactory(connectionString: database.ConnectionString);
        var user = await AddUserAsync(identity);
        using (var scope = identity.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
            db.OutgoingMails.Add(OutgoingMail.For(user, MailKind.AlreadyRegistered, DateTime.UtcNow));
            db.AccountTokens.Add(AccountToken.Create(user, TokenPurpose.PasswordReset, DateTime.UtcNow).Token);
            await db.SaveChangesAsync(Cancel);
        }

        var before = await TablesNamingAsync(identity, user);
        using var response = await DeleteAsync(identity, await LoginTokenAsync(identity, user.Email!), Password);
        var after = await TablesNamingAsync(identity, user);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal([nameof(Account), nameof(AccountToken), nameof(OutgoingMail)], before);
        Assert.Equal([nameof(DeletionOperation), nameof(OutboxMessage)], after);
    }

    private static async Task<IReadOnlyList<string>> TablesNamingAsync(IdentityFactory identity, Account user)
    {
        string[] traces = [user.Id.ToString("D"), user.Email!, user.Pseudonym!, user.PasswordHash];
        using var scope = identity.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        await db.Database.OpenConnectionAsync(Cancel);
        var found = new List<string>();
        foreach (IEntityType entity in db.Model.GetEntityTypes())
        {
            await using var command = db.Database.GetDbConnection().CreateCommand();
            command.CommandText = $"SELECT * FROM `{entity.GetTableName()}`";
            await using var reader = await command.ExecuteReaderAsync(Cancel);
            var named = false;
            while (await reader.ReadAsync(Cancel))
            {
                for (var column = 0; column < reader.FieldCount; column++)
                {
                    var text = reader.GetValue(column) switch
                    {
                        byte[] { Length: 16 } bytes => new Guid(bytes).ToString("D"),
                        var value => Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? "",
                    };
                    named |= traces.Any(trace => text.Contains(trace, StringComparison.OrdinalIgnoreCase));
                }
            }

            if (named)
            {
                found.Add(entity.ClrType.Name);
            }
        }

        return [.. found.Order(StringComparer.Ordinal)];
    }

    private static async Task<HttpResponseMessage> DeleteAsync(IdentityFactory identity, string token, string? password)
    {
        using var client = PasswordChangeTests.ClientWith(identity, token);
        return await client.PostAsJsonAsync(Path, new { currentPassword = password }, Cancel);
    }

    private static async Task<DeletionTrigger?> TriggerAsync(IdentityFactory identity, Guid accountId)
    {
        using var scope = identity.Services.CreateScope();
        return (await scope.ServiceProvider.GetRequiredService<IdentityDbContext>().DeletionOperations
            .SingleAsync(operation => operation.UserId == accountId.ToString("D"), Cancel)).Trigger;
    }

    private static async Task<Account> AddUserAsync(IdentityFactory identity)
    {
        using var scope = identity.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var account = Account.CreateUser(
            $"anna-{Guid.NewGuid():N}@example.org", $"Fuchs{RandomNumberGenerator.GetHexString(10)}", 1990, PasswordHasher.Hash(Password), DateTime.UtcNow);
        account.Consent("terms-1", "privacy-1", DateTime.UtcNow);
        account.Confirm(DateTime.UtcNow);
        db.Accounts.Add(account);
        await db.SaveChangesAsync(Cancel);
        return account;
    }

    private static async Task<string> LoginTokenAsync(IdentityFactory identity, string login)
    {
        using var response = await identity.LoginAsync(login, Password);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonElement>(Cancel)).GetProperty("access_token").GetString()!;
    }

    private static async Task<bool> ExistsAsync(IdentityFactory identity, Guid id)
    {
        using var scope = identity.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<IdentityDbContext>().Accounts.AnyAsync(account => account.Id == id, Cancel);
    }

    // How many UserDeleted of this account are in the outbox, sent or not.
    private static async Task<int> EventsAsync(IdentityFactory identity, Guid id)
    {
        using var scope = identity.Services.CreateScope();
        var subject = EventRoute.For(typeof(UserDeleted)).Subject;
        var payloads = await scope.ServiceProvider.GetRequiredService<IdentityDbContext>().Set<OutboxMessage>()
            .Where(message => message.Subject == subject)
            .Select(message => message.Payload)
            .ToListAsync(Cancel);
        return payloads.Count(payload => JsonSerializer.Deserialize<UserDeleted>(payload, JsonSerializerOptions.Web)!.UserId == id.ToString("D"));
    }

    private static async Task AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status, string code, string title)
    {
        Assert.Equal(status, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(Cancel);
        Assert.Equal((code, title), (problem.GetProperty("code").GetString(), problem.GetProperty("title").GetString()));
    }
}

// The token check answers before anything of the account is looked at, so it needs no database.
public sealed class AccountDeletionTokenTests
{
    [Fact]
    public async Task WithoutAUsersToken_IsRefused()
    {
        await using var identity = new IdentityFactory();
        using var nobody = PasswordChangeTests.ClientWith(identity, null);
        using var technical = PasswordChangeTests.ClientWith(identity, await identity.GetTokenAsync());

        using var withoutToken = await nobody.PostAsJsonAsync("/accounts/deletion", new { currentPassword = "x" }, TestContext.Current.CancellationToken);
        using var asClient = await technical.PostAsJsonAsync("/accounts/deletion", new { currentPassword = "x" }, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, withoutToken.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, asClient.StatusCode);
    }
}