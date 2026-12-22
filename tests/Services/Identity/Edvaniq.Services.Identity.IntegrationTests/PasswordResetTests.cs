using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

using Edvaniq.Services.Identity.Api.Tokens;
using Edvaniq.Services.Identity.Application;
using Edvaniq.Services.Identity.Domain;
using Edvaniq.Services.Identity.Infrastructure;
using Edvaniq.Services.Identity.Infrastructure.Mail;
using Edvaniq.Testing;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Services.Identity.IntegrationTests;

// #253 reset by mail link, #267 limits per account without telling who has one
public sealed partial class PasswordResetTests(IdentityDatabase database) : IClassFixture<IdentityDatabase>
{
    private const string Notice =
        "Wenn es ein Konto mit dieser Adresse gibt, ist eine Mail unterwegs. Kommt keine, prüf den Spam-Ordner und versuch es später noch einmal.";

    private static readonly string Password = NewPassword();

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Link_SetsTheNewPassword_AndOnlyTheNewOneLogsIn()
    {
        await using var identity = new IdentityFactory(connectionString: database.ConnectionString);
        var email = await ActiveUserAsync(identity);
        var next = NewPassword();

        await RequestAsync(identity, email);
        var token = Assert.Single(await SentTokensAsync(identity, email));
        using var done = await CompleteAsync(identity, token, next);
        using var newLogin = await identity.LoginAsync(email, next);
        using var oldLogin = await identity.LoginAsync(email, Password);

        Assert.Equal(HttpStatusCode.NoContent, done.StatusCode);
        Assert.Equal(HttpStatusCode.OK, newLogin.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, oldLogin.StatusCode);
        var sent = Assert.Single(identity.Services.GetRequiredService<RecordingMailSender>().Sent, mail => mail.To == email);
        Assert.Contains(IdentityFactory.PublicBaseUrl + "konto/passwort-neu#t=", sent.Body, StringComparison.Ordinal);
        var lines = string.Join('\n', identity.Logs.Entries.Select(entry => entry.Text));
        Assert.DoesNotContain(token, lines, StringComparison.Ordinal);
        Assert.DoesNotContain(next, lines, StringComparison.Ordinal);
        Assert.DoesNotContain(email, lines, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task UsedLink_IsRefused()
    {
        await using var identity = new IdentityFactory(connectionString: database.ConnectionString);
        var email = await ActiveUserAsync(identity);
        await RequestAsync(identity, email);
        var token = Assert.Single(await SentTokensAsync(identity, email));
        using (await CompleteAsync(identity, token, NewPassword()))
        {
        }

        var again = NewPassword();
        using var response = await CompleteAsync(identity, token, again);

        await AssertRefusedAsync(response, "token_used");
        using var login = await identity.LoginAsync(email, again);
        Assert.NotEqual(HttpStatusCode.OK, login.StatusCode);
    }

    // Of several uses of one link at once, exactly one sets its password.
    [Fact]
    public async Task OneLink_UsedAtTheSameTime_SetsOnePassword()
    {
        await using var identity = new IdentityFactory(connectionString: database.ConnectionString);
        var email = await ActiveUserAsync(identity);
        await RequestAsync(identity, email);
        var token = Assert.Single(await SentTokensAsync(identity, email));

        var responses = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => CompleteAsync(identity, token, NewPassword())));

        Assert.Single(responses, response => response.StatusCode == HttpStatusCode.NoContent);
        Assert.Equal(4, responses.Count(response => response.StatusCode == HttpStatusCode.BadRequest));
        foreach (var response in responses)
        {
            response.Dispose();
        }
    }

    [Fact]
    public async Task ExpiredLink_IsRefused_AndTheOldPasswordStays()
    {
        var time = new TestTime();
        await using var identity = new IdentityFactory(connectionString: database.ConnectionString, time: time);
        var email = await ActiveUserAsync(identity);
        await RequestAsync(identity, email);
        var token = Assert.Single(await SentTokensAsync(identity, email));
        time.Advance(AccountToken.LifetimeOf(TokenPurpose.PasswordReset));

        using var response = await CompleteAsync(identity, token, NewPassword());

        await AssertRefusedAsync(response, "token_expired");
        using var login = await identity.LoginAsync(email, Password);
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
    }

    // A newer link replaces the older one.
    [Fact]
    public async Task NewerLink_ReplacesTheOlder()
    {
        var time = new TestTime();
        await using var identity = new IdentityFactory(connectionString: database.ConnectionString, time: time);
        var email = await ActiveUserAsync(identity);
        await RequestAsync(identity, email);
        await SentTokensAsync(identity, email);
        time.Advance(SystemMails.PerAccountPause);
        await RequestAsync(identity, email);
        var tokens = await SentTokensAsync(identity, email);
        Assert.Equal(2, tokens.Count);

        using var older = await CompleteAsync(identity, tokens[0], NewPassword());
        using var newer = await CompleteAsync(identity, tokens[1], NewPassword());

        await AssertRefusedAsync(older, "token_used");
        Assert.Equal(HttpStatusCode.NoContent, newer.StatusCode);
    }

    // The rules of registration, with the same sentences. A password against them costs no link.
    [Theory]
    [InlineData("zu kurz")]
    [InlineData(null)]
    public async Task PasswordAgainstTheRules_IsRefused_AndTheLinkStays(string? password)
    {
        await using var identity = new IdentityFactory(connectionString: database.ConnectionString);
        var email = await ActiveUserAsync(identity);
        await RequestAsync(identity, email);
        var token = Assert.Single(await SentTokensAsync(identity, email));

        using var tooShort = await CompleteAsync(identity, token, password);
        using var tooLong = await CompleteAsync(identity, token, new string('x', PasswordHasher.MaximumLength + 1));
        using var done = await CompleteAsync(identity, token, NewPassword());

        Assert.Equal(PasswordPolicy.Violation(password), await AssertRefusedAsync(tooShort, "password_rules"));
        Assert.Equal(PasswordPolicy.Violation(new string('x', PasswordHasher.MaximumLength + 1)), await AssertRefusedAsync(tooLong, "password_rules"));
        Assert.Equal(HttpStatusCode.NoContent, done.StatusCode);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not-a-token")]
    public async Task UnknownLink_IsRefused(string? token)
    {
        await using var identity = new IdentityFactory(connectionString: database.ConnectionString);

        using var response = await CompleteAsync(identity, token, NewPassword());

        await AssertRefusedAsync(response, "token_invalid");
    }

    // A link of another purpose opens nothing here.
    [Fact]
    public async Task ConfirmationLink_IsNoResetLink()
    {
        await using var identity = new IdentityFactory(connectionString: database.ConnectionString);
        var account = Account.CreateUser($"reset-{Guid.NewGuid():N}@example.org", "Lernfuchs", 2000, PasswordHasher.Hash(Password), DateTime.UtcNow);
        await StoreAsync(identity, db => db.Accounts.Add(account));
        using (var scope = identity.Services.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<SystemMails>().Confirmation(account);
            await scope.ServiceProvider.GetRequiredService<IdentityDbContext>().SaveChangesAsync(Cancel);
        }

        await identity.Services.GetRequiredService<MailDispatcher>().SendDueAsync(Cancel);
        var sent = Assert.Single(identity.Services.GetRequiredService<RecordingMailSender>().Sent, mail => mail.To == account.Email);

        using var response = await CompleteAsync(identity, TokenIn(sent.Body), NewPassword());

        await AssertRefusedAsync(response, "token_invalid");
    }

    // A new password lifts the lock after wrong passwords (#252).
    [Fact]
    public async Task Reset_LiftsTheLoginLock()
    {
        await using var identity = new IdentityFactory(connectionString: database.ConnectionString);
        var email = await ActiveUserAsync(identity);
        for (var attempt = 0; attempt < LoginLock.MaxFailures; attempt++)
        {
            using var wrong = await identity.LoginAsync(email, "a wrong password");
        }

        using (var locked = await identity.LoginAsync(email, Password))
        {
            Assert.Equal(HttpStatusCode.TooManyRequests, locked.StatusCode);
        }

        await RequestAsync(identity, email);
        var next = NewPassword();
        using (await CompleteAsync(identity, Assert.Single(await SentTokensAsync(identity, email)), next))
        {
        }

        using var login = await identity.LoginAsync(email, next);
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
    }

    // A changed password ends the open reset links too (#254).
    [Fact]
    public async Task PasswordChange_EndsOpenLinks()
    {
        await using var identity = new IdentityFactory(connectionString: database.ConnectionString);
        var email = await ActiveUserAsync(identity);
        await RequestAsync(identity, email);
        var token = Assert.Single(await SentTokensAsync(identity, email));

        using (var login = await identity.LoginAsync(email, Password))
        {
            var accessToken = (await login.Content.ReadFromJsonAsync<JsonElement>(Cancel)).GetProperty("access_token").GetString();
            using var client = PasswordChangeTests.ClientWith(identity, accessToken);
            using var changed = await client.PostAsJsonAsync("/accounts/password", new { currentPassword = Password, newPassword = NewPassword() }, Cancel);
            Assert.Equal(HttpStatusCode.NoContent, changed.StatusCode);
        }

        using var response = await CompleteAsync(identity, token, NewPassword());

        await AssertRefusedAsync(response, "token_used");
    }

    // Same answer for every address, a mail only to the active account
    [Fact]
    public async Task Request_AnswersTheSame_ForAnyAddress()
    {
        await using var identity = new IdentityFactory(connectionString: database.ConnectionString);
        var active = await ActiveUserAsync(identity);
        var unconfirmed = $"reset-{Guid.NewGuid():N}@example.org";
        await StoreAsync(identity, db => db.Accounts.Add(Account.CreateUser(unconfirmed, "Lernfuchs", 2000, PasswordHasher.Hash(Password), DateTime.UtcNow)));

        var answers = new[]
        {
            await RequestAsync(identity, active),
            await RequestAsync(identity, unconfirmed),
            await RequestAsync(identity, $"nobody-{Guid.NewGuid():N}@example.org"),
            await RequestAsync(identity, "kein-at"),
            await RequestAsync(identity, null),
        };

        Assert.All(answers, answer => Assert.Equal(answers[0], answer));
        var body = JsonDocument.Parse(answers[0]).RootElement;
        Assert.Equal(Notice, body.GetProperty("notice").GetString());
        Assert.False(body.GetProperty("mailDelayed").GetBoolean());
        Assert.Single(await SentTokensAsync(identity, active));
        Assert.Empty(await SentTokensAsync(identity, unconfirmed));
    }

    // #267: over the limit no mail but the same answer, a day later mails go again
    [Fact]
    public async Task Requests_AreLimitedPerAccount_AndTheLimitLifts()
    {
        var time = new TestTime();
        await using var identity = new IdentityFactory(connectionString: database.ConnectionString, time: time);
        var email = await ActiveUserAsync(identity);

        var first = await RequestAsync(identity, email);
        var tooSoon = await RequestAsync(identity, email);
        Assert.Single(await SentTokensAsync(identity, email));
        for (var i = 1; i < SystemMails.PerAccountPerDay; i++)
        {
            time.Advance(SystemMails.PerAccountPause);
            await RequestAsync(identity, email);
        }

        time.Advance(SystemMails.PerAccountPause);
        var overTheLimit = await RequestAsync(identity, email);
        Assert.Equal(SystemMails.PerAccountPerDay, (await SentTokensAsync(identity, email)).Count);
        Assert.Equal(first, tooSoon);
        Assert.Equal(first, overTheLimit);

        time.Advance(TimeSpan.FromDays(1));
        await RequestAsync(identity, email);
        Assert.Equal(SystemMails.PerAccountPerDay + 1, (await SentTokensAsync(identity, email)).Count);
    }

    // #267: reset and registration share the limit of the account
    [Fact]
    public async Task ResetAndRegistration_ShareTheLimit()
    {
        var time = new TestTime();
        await using var identity = new IdentityFactory(connectionString: database.ConnectionString, time: time);
        var email = await ActiveUserAsync(identity);
        await RequestAsync(identity, email);
        string code;
        using (var scope = identity.Services.CreateScope())
        {
            code = (await scope.ServiceProvider.GetRequiredService<InviteService>().CreateAsync(1, Cancel))[0].Code;
        }

        using var registered = await identity.CreateClient().PostAsJsonAsync(
            "/accounts",
            new { email, password = NewPassword(), inviteCode = code, pseudonym = "Jemand", birthYear = 2000, acceptedTermsVersion = "vorlaeufig-1", acceptedPrivacyVersion = "vorlaeufig-1" },
            Cancel);

        Assert.Equal(HttpStatusCode.Accepted, registered.StatusCode);
        var id = (await FindAsync(identity, email)).Id;
        var kinds = Query(identity, db => db.OutgoingMails.Where(mail => mail.AccountId == id).Select(mail => mail.Kind).ToList());
        Assert.Equal([MailKind.PasswordReset], kinds);
    }

    // Many requests at once count like one after the other: one mail at most.
    [Fact]
    public async Task ManyRequestsAtOnce_QueueOneMail()
    {
        await using var identity = new IdentityFactory(connectionString: database.ConnectionString);
        var email = await ActiveUserAsync(identity);

        await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => RequestAsync(identity, email)));

        Assert.Single(await SentTokensAsync(identity, email));
    }

    private static string NewPassword() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(18));

    private static async Task<string> ActiveUserAsync(IdentityFactory identity)
    {
        var email = $"reset-{Guid.NewGuid():N}@example.org";
        var account = Account.CreateUser(email, "Lernfuchs", 2000, PasswordHasher.Hash(Password), DateTime.UtcNow);
        await StoreAsync(identity, db => db.Accounts.Add(account));
        using var scope = identity.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IdentityDbContext>().Accounts
            .Where(item => item.Id == account.Id)
            .ExecuteUpdateAsync(set => set.SetProperty(item => item.Status, AccountStatus.Active), Cancel);
        return email;
    }

    private static async Task<string> RequestAsync(IdentityFactory identity, string? email)
    {
        using var response = await identity.CreateClient().PostAsJsonAsync("/accounts/password-resets", new { email }, Cancel);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        return await response.Content.ReadAsStringAsync(Cancel);
    }

    private static Task<HttpResponseMessage> CompleteAsync(IdentityFactory identity, string? token, string? password) =>
        identity.CreateClient().PostAsJsonAsync("/accounts/password-resets/complete", new { token, password }, Cancel);

    // The title of the problem, after checking status and code.
    private static async Task<string?> AssertRefusedAsync(HttpResponseMessage response, string code)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(Cancel);
        Assert.Equal(code, problem.GetProperty("code").GetString());
        return problem.GetProperty("title").GetString();
    }

    // Sends what is due, then the tokens of every reset link the address got so far, oldest first.
    private static async Task<List<string>> SentTokensAsync(IdentityFactory identity, string email)
    {
        await identity.Services.GetRequiredService<MailDispatcher>().SendDueAsync(Cancel);
        return [.. identity.Services.GetRequiredService<RecordingMailSender>().Sent
            .Where(mail => mail.To == email.ToLowerInvariant() && mail.Subject == "Neues Passwort für Edvaniq")
            .Select(mail => TokenIn(mail.Body))];
    }

    private static string TokenIn(string body) => Uri.UnescapeDataString(TokenPattern().Match(body).Groups[1].Value);

    private static async Task<Account> FindAsync(IdentityFactory identity, string email)
    {
        using var scope = identity.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<IdentityDbContext>().Accounts.AsNoTracking()
            .SingleAsync(account => account.Email == email, Cancel);
    }

    private static async Task StoreAsync(IdentityFactory identity, Action<IdentityDbContext> change)
    {
        using var scope = identity.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        change(db);
        await db.SaveChangesAsync(Cancel);
    }

    private static T Query<T>(IdentityFactory identity, Func<IdentityDbContext, T> query)
    {
        using var scope = identity.Services.CreateScope();
        return query(scope.ServiceProvider.GetRequiredService<IdentityDbContext>());
    }

    [GeneratedRegex(@"#t=(\S+)")]
    private static partial Regex TokenPattern();
}