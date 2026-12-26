using Edvaniq.BuildingBlocks.Web;
using Edvaniq.Services.Identity.Api.Accounts;
using Edvaniq.Services.Identity.Domain;
using Edvaniq.Services.Identity.Infrastructure;
using Edvaniq.Testing;

using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Services.Identity.IntegrationTests;

// #573: an account's data for the user it belongs to, without anything that opens the account.
public sealed class ExportCommandTests(IdentityDatabase database) : IClassFixture<IdentityDatabase>
{
    private const string PasswordHash = "pbkdf2-sha256$600000$secret-of-the-account";

    [Fact]
    public async Task Export_HoldsTheAccountAndItsConsent_ButNoSecretsAndNobodyElse()
    {
        await using var identity = new IdentityFactory(connectionString: database.ConnectionString);
        var (alice, token) = await AddAccountAsync(identity);
        var (bob, _) = await AddAccountAsync(identity);

        var export = UserExport.Of(identity.Services, alice.Id.ToString("D"));

        var account = Assert.Single(export.Tables.GetProperty("account").EnumerateArray());
        Assert.Equal(alice.Email, account.GetProperty("email").GetString());
        Assert.Equal(alice.PendingEmail, account.GetProperty("pendingEmail").GetString());
        Assert.NotEqual(System.Text.Json.JsonValueKind.Null, account.GetProperty("suspendedAt").ValueKind);
        Assert.Equal("Lernfuchs", account.GetProperty("pseudonym").GetString());
        Assert.Equal(2000, account.GetProperty("birthYear").GetInt32());
        Assert.Equal("terms-1", account.GetProperty("termsVersion").GetString());
        Assert.Equal("privacy-1", account.GetProperty("privacyVersion").GetString());
        Assert.NotEqual(default, account.GetProperty("createdAt").GetDateTime());
        Assert.NotEqual(default, account.GetProperty("consentedAt").GetDateTime());
        Assert.Equal("2026-05-04", account.GetProperty("unusedSince").GetString());
        Assert.NotEqual(default, account.GetProperty("deletionNoticeAt").GetDateTime());
        Assert.Single(export.Tables.GetProperty("outgoingMail").EnumerateArray());
        string[] hidden = [PasswordHash, token.Hash, "passwordHash", bob.Email!, bob.Id.ToString("D")];
        Assert.All(hidden, value => Assert.DoesNotContain(value, export.Json + export.Html, StringComparison.OrdinalIgnoreCase));
    }

    // The account may be gone already, every service answers that the same way.
    [Fact]
    public async Task Export_OfAnUnknownAccount_IsEmpty()
    {
        await using var identity = new IdentityFactory(connectionString: database.ConnectionString);
        using var output = new MemoryStream();
        using var error = new StringWriter();

        var exitCode = ExportCommand.Run(identity.Services, ["export", $"{Guid.NewGuid()}"], output, error);

        Assert.Equal((ExportCommand.Ok, ""), (exitCode, error.ToString()));
        Assert.All(UserExport.Read(output.ToArray()).Rows, table => Assert.Equal(0, table.Value));
    }

    [Fact]
    public async Task AccountId_FindsTheAccountByAddressOrName_AndPrintsNothingElse()
    {
        await using var identity = new IdentityFactory(connectionString: database.ConnectionString);
        var (alice, _) = await AddAccountAsync(identity);
        var name = $"team-{Guid.NewGuid():N}"[..20];
        await identity.SetAccountAsync(name, "a long enough password");

        var byAddress = await AccountIdAsync(identity, alice.Email!.ToUpperInvariant());
        var byName = await AccountIdAsync(identity, name);
        var unknown = await AccountIdAsync(identity, "nobody@example.org");

        Assert.Equal((AccountCommand.Ok, alice.Id.ToString("D"), ""), byAddress);
        Assert.Equal(AccountCommand.Ok, byName.ExitCode);
        Assert.True(Guid.TryParseExact(byName.Output, "D", out _));
        Assert.Equal((AccountCommand.Unknown, "", "no account"), unknown);
    }

    private static async Task<(int ExitCode, string Output, string Error)> AccountIdAsync(IdentityFactory identity, string login)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exitCode = await AccountCommand.RunAsync(identity.Services, ["account", "id", login], new StringReader(""), output, error);
        return (exitCode, output.ToString().Trim(), error.ToString().Trim());
    }

    private static async Task<(Account Account, AccountToken Token)> AddAccountAsync(IdentityFactory identity)
    {
        var now = DateTime.UtcNow;
        var account = Account.CreateUser($"user-{Guid.NewGuid():N}@example.org", "Lernfuchs", 2000, PasswordHash, now);
        account.Consent("terms-1", "privacy-1", now);
        account.RequestEmail("new-" + account.Email);
        account.Suspend(now);
        account.Confirm(new DateTime(2026, 5, 4, 12, 0, 0, DateTimeKind.Utc));
        account.DeletionNoticeSent(now);
        var (token, _) = AccountToken.Create(account, TokenPurpose.Confirmation, now);
        using var scope = identity.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        db.Accounts.Add(account);
        db.AccountTokens.Add(token);
        db.OutgoingMails.Add(OutgoingMail.For(account, MailKind.Confirmation, now));
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        return (account, token);
    }
}