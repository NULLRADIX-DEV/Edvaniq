using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;

using Edvaniq.BuildingBlocks.Messaging;
using Edvaniq.Services.Identity.Api.Accounts;
using Edvaniq.Services.Identity.Application;
using Edvaniq.Services.Identity.Domain;
using Edvaniq.Services.Identity.Infrastructure;
using Edvaniq.Services.Identity.Infrastructure.Mail;
using Edvaniq.Testing;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;

namespace Edvaniq.Services.Identity.IntegrationTests;

// #1279: the operator shuts any account and opens it again, nobody outside can tell.
public sealed partial class SuspensionTests(IdentityDatabase database) : IClassFixture<IdentityDatabase>
{
    private const string Password = "ein langes Passwort";

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    // Word for word the answer of an unknown address, and it counts as a wrong password.
    [Theory]
    [InlineData(AccountStatus.Active)]
    [InlineData(AccountStatus.AwaitingApproval)]
    [InlineData(AccountStatus.Unconfirmed)]
    public async Task Login_AnswersLikeForAnUnknownAddress(AccountStatus status)
    {
        await using var identity = NewIdentity();
        var account = await AddAsync(identity, status);
        using var before = await identity.LoginAsync(account.Email!, Password);
        var answerBefore = await before.Content.ReadAsStringAsync(Cancel);

        Assert.Equal((AccountCommand.Ok, "suspended"), await RunAsync(identity, "suspend", account.Email!));
        using var refused = await identity.LoginAsync(account.Email!, Password);
        using var unknown = await identity.LoginAsync(NewEmail(), Password);

        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Equal(await unknown.Content.ReadAsStringAsync(Cancel), await refused.Content.ReadAsStringAsync(Cancel));

        Assert.Equal((AccountCommand.Ok, "unsuspended"), await RunAsync(identity, "unsuspend", account.Email!));
        using var after = await identity.LoginAsync(account.Email!, Password);
        Assert.Equal(before.StatusCode, after.StatusCode);
        if (status != AccountStatus.Active)
        {
            Assert.Equal(answerBefore, await after.Content.ReadAsStringAsync(Cancel));
        }
    }

    // The right password counts as a wrong one, else the lock would tell them apart.
    [Fact]
    public async Task RightPassword_LocksTheLogin_LikeAWrongOne()
    {
        await using var identity = NewIdentity();
        var account = await AddAsync(identity);
        await RunAsync(identity, "suspend", account.Email!);
        var unknown = NewEmail();
        var (answers, expected) = (new List<HttpStatusCode>(), new List<HttpStatusCode>());

        for (var i = 0; i < 7; i++)
        {
            using var refused = await identity.LoginAsync(account.Email!, Password);
            using var wrong = await identity.LoginAsync(unknown, Password);
            answers.Add(refused.StatusCode);
            expected.Add(wrong.StatusCode);
        }

        Assert.Equal(expected, answers);
        Assert.Equal(HttpStatusCode.TooManyRequests, answers[^1]);
    }

    // The token issued before is the last one and ends within the hour.
    [Fact]
    public async Task RunningLogin_EndsWithinAnHour_AndNoTokenFollows()
    {
        var time = new TestTime();
        await using var identity = NewIdentity(time);
        var account = await AddAsync(identity);
        var token = new JsonWebToken(await TokenAsync(identity, account.Email!));

        await RunAsync(identity, "suspend", account.Email!);

        Assert.InRange(token.ValidTo, DateTime.MinValue, time.GetUtcNow().UtcDateTime.AddHours(1));
        time.Advance(TimeSpan.FromHours(1));
        Assert.True(token.ValidTo <= time.GetUtcNow().UtcDateTime);
        using var login = await identity.LoginAsync(account.Email!, Password);
        Assert.Equal(HttpStatusCode.BadRequest, login.StatusCode);
    }

    // Whoever took over an account can no longer change its password or delete it.
    [Fact]
    public async Task RunningLogin_IsTurnedAwayAtIdentity_AtOnce()
    {
        await using var identity = NewIdentity();
        var account = await AddAsync(identity);
        var client = identity.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", await TokenAsync(identity, account.Email!));
        await RunAsync(identity, "suspend", account.Email!);

        using var profile = await client.GetAsync("/accounts/me", Cancel);
        using var password = await client.PostAsJsonAsync(
            "/accounts/password", new { currentPassword = Password, newPassword = "ein anderes Passwort" }, Cancel);
        using var deletion = await client.PostAsJsonAsync("/accounts/deletion", new { currentPassword = Password }, Cancel);

        Assert.Equal(
            [HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized],
            [profile.StatusCode, password.StatusCode, deletion.StatusCode]);
        Assert.Equal(account.PasswordHash, Find(identity, account.Id)!.PasswordHash);

        await RunAsync(identity, "unsuspend", account.Email!);
        using var again = await client.GetAsync("/accounts/me", Cancel);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
    }

    // Reset and resend answer as ever and send nothing.
    [Theory]
    [InlineData("/accounts/password-resets", AccountStatus.Active)]
    [InlineData("/accounts/confirmations/resend", AccountStatus.Unconfirmed)]
    public async Task AskingForAMail_AnswersLikeForAnUnknownAddress_AndSendsNone(string path, AccountStatus status)
    {
        await using var identity = NewIdentity();
        var account = await AddAsync(identity, status);
        await RunAsync(identity, "suspend", account.Email!);

        using var suspended = await identity.CreateClient().PostAsJsonAsync(path, new { email = account.Email }, Cancel);
        using var unknown = await identity.CreateClient().PostAsJsonAsync(path, new { email = NewEmail() }, Cancel);

        Assert.Equal(unknown.StatusCode, suspended.StatusCode);
        Assert.Equal(await unknown.Content.ReadAsStringAsync(Cancel), await suspended.Content.ReadAsStringAsync(Cancel));
        Assert.False(Query(identity, db => db.OutgoingMails.Any(mail => mail.AccountId == account.Id)));

        await RunAsync(identity, "unsuspend", account.Email!);
        using (await identity.CreateClient().PostAsJsonAsync(path, new { email = account.Email }, Cancel))
        {
        }

        Assert.True(Query(identity, db => db.OutgoingMails.Any(mail => mail.AccountId == account.Id)));
    }

    // Links sent before do nothing and work again afterwards, unless they ran out.
    [Theory]
    [InlineData(TokenPurpose.PasswordReset, AccountStatus.Active)]
    [InlineData(TokenPurpose.Confirmation, AccountStatus.Unconfirmed)]
    public async Task OpenLink_IsInvalidWhileSuspended_AndNotUsedUp(TokenPurpose purpose, AccountStatus status)
    {
        await using var identity = NewIdentity();
        var account = await AddAsync(identity, status);
        var address = await AskAsync(identity, account, purpose);
        await SendAsync(identity);
        var link = LinkOf(identity, address);
        await RunAsync(identity, "suspend", account.Email!);

        using (var refused = await UseAsync(identity, purpose, link))
        {
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
            var problem = await refused.Content.ReadFromJsonAsync<JsonElement>(Cancel);
            Assert.Equal("token_invalid", problem.GetProperty("code").GetString());
        }

        var kept = Find(identity, account.Id)!;
        Assert.Equal((account.PasswordHash, account.Email, status), (kept.PasswordHash, kept.Email, kept.Status));
        await RunAsync(identity, "unsuspend", account.Email!);
        using var used = await UseAsync(identity, purpose, link);
        Assert.Equal(HttpStatusCode.NoContent, used.StatusCode);
    }

    // A mail with a link that still waits is dropped.
    [Theory]
    [InlineData(TokenPurpose.PasswordReset, AccountStatus.Active)]
    [InlineData(TokenPurpose.Confirmation, AccountStatus.Unconfirmed)]
    public async Task WaitingMailWithALink_IsDropped(TokenPurpose purpose, AccountStatus status)
    {
        await using var identity = NewIdentity();
        var account = await AddAsync(identity, status);
        var address = await AskAsync(identity, account, purpose);
        await RunAsync(identity, "suspend", account.Email!);

        await SendAsync(identity);

        Assert.DoesNotContain(Sent(identity), mail => mail.To == address);
        Assert.False(Query(identity, db => db.OutgoingMails.Any(mail => mail.AccountId == account.Id && mail.SentAt == null)));
        Assert.False(Query(identity, db => db.AccountTokens.Any(token => token.AccountId == account.Id)));
    }

    // Every column but the suspension stays, and no service hears of it.
    [Fact]
    public async Task Data_StaysAsItIs()
    {
        await using var identity = NewIdentity();
        var account = await AddAsync(identity, AccountStatus.AwaitingApproval);
        var before = Columns(identity, account.Id);

        await RunAsync(identity, "suspend", account.Email!);
        var suspended = Columns(identity, account.Id);
        await RunAsync(identity, "unsuspend", account.Email!);

        Assert.Equal([nameof(Account.SuspendedAt)], before.Keys.Where(name => !Equals(before[name], suspended[name])));
        Assert.Equal(before, Columns(identity, account.Id));
        Assert.False(Query(identity, db => db.Set<OutboxMessage>().Any(message => message.Payload.Contains(account.Id.ToString()))));
    }

    // Unconfirmed for too long, but the sweep waits for the end of the suspension.
    [Fact]
    public async Task UnconfirmedAccount_SurvivesTheSweep_WhileSuspended()
    {
        var time = new TestTime();
        await using var identity = NewIdentity(time);
        var account = await AddAsync(identity, AccountStatus.Unconfirmed);
        await RunAsync(identity, "suspend", account.Email!);
        time.Advance(AccountSweep.UnconfirmedFor + TimeSpan.FromDays(1));
        var sweep = identity.Services.GetRequiredService<AccountSweep>();

        sweep.Sweep();
        Assert.NotNull(Find(identity, account.Id));

        await RunAsync(identity, "unsuspend", account.Email!);
        sweep.Sweep();
        Assert.Null(Find(identity, account.Id));
    }

    [Fact]
    public async Task UnconfirmedAccount_KeepsItsAddress_WhileSuspended()
    {
        await using var identity = NewIdentity();
        var account = await AddAsync(identity, AccountStatus.Unconfirmed);
        var other = await AddAsync(identity);
        await RunAsync(identity, "suspend", account.Email!);

        await RegisterAsync(identity, account.Email!);
        Assert.Equal((AccountCommand.Unknown, "address in use"), await CorrectEmailAsync(identity, other.Email!, account.Email!));
        Assert.Equal(account.PasswordHash, Find(identity, account.Id)!.PasswordHash);

        await RunAsync(identity, "unsuspend", account.Email!);
        await RegisterAsync(identity, account.Email!);
        Assert.Null(Find(identity, account.Id));
    }

    // A stolen account goes back to its owner without the thief getting in once.
    [Fact]
    public async Task StolenAccount_GetsBackToItsOwner_WhileTheThiefStaysOut()
    {
        var time = new TestTime();
        await using var identity = NewIdentity(time);
        var account = await AddAsync(identity);
        await AskAsync(identity, account, TokenPurpose.PasswordReset);
        await SendAsync(identity);
        var oldLink = LinkOf(identity, account.Email!);
        await RunAsync(identity, "suspend", account.Email!);
        var owner = NewEmail();

        Assert.Equal((AccountCommand.Ok, "waits for confirmation"), await CorrectEmailAsync(identity, account.Email!, owner));
        await SendAsync(identity);
        using (var confirmed = await UseAsync(identity, TokenPurpose.EmailChange, LinkOf(identity, owner)))
        {
            Assert.Equal(HttpStatusCode.NoContent, confirmed.StatusCode);
        }

        var returned = Find(identity, account.Id)!;
        Assert.Equal(owner, returned.Email);
        Assert.NotNull(returned.SuspendedAt);
        await AssertNoLoginAsync(identity, owner, Password);

        Assert.Equal(
            (AccountCommand.Ok, "unsuspended"),
            await RunAsync(identity, ["account", "unsuspend", AccountCommand.NewPasswordOption], $"{owner}\n"));
        await AssertNoLoginAsync(identity, owner, Password);
        using (var stale = await UseAsync(identity, TokenPurpose.PasswordReset, oldLink))
        {
            Assert.Equal(HttpStatusCode.BadRequest, stale.StatusCode);
        }

        time.Advance(SystemMails.PerAccountPause);
        using (await identity.CreateClient().PostAsJsonAsync("/accounts/password-resets", new { email = owner }, Cancel))
        {
        }

        await SendAsync(identity);
        using (var reset = await UseAsync(identity, TokenPurpose.PasswordReset, LinkOf(identity, owner)))
        {
            Assert.Equal(HttpStatusCode.NoContent, reset.StatusCode);
        }

        using var login = await identity.LoginAsync(owner, "ein anderes Passwort");
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
    }

    // A change of address under way could be the thief's, it ends with the suspension.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ChangeStartedBefore_EndsWithTheSuspension(bool mailSent)
    {
        await using var identity = NewIdentity();
        var account = await AddAsync(identity);
        var email = NewEmail();
        await CorrectEmailAsync(identity, account.Email!, email);
        if (mailSent)
        {
            await SendAsync(identity);
        }

        Assert.Equal(
            (AccountCommand.Ok, "suspended, the waiting new address is withdrawn"), await RunAsync(identity, "suspend", account.Email!));

        await SendAsync(identity);
        if (mailSent)
        {
            using var response = await UseAsync(identity, TokenPurpose.EmailChange, LinkOf(identity, email));
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }
        else
        {
            Assert.DoesNotContain(Sent(identity), mail => mail.To == email);
        }

        var kept = Find(identity, account.Id)!;
        Assert.Equal((account.Email, null), (kept.Email, kept.PendingEmail));
    }

    // Opened too early, the reset would go to the thief's address.
    [Fact]
    public async Task NewPassword_WaitsForTheNewAddress()
    {
        var time = new TestTime();
        await using var identity = NewIdentity(time);
        var account = await AddAsync(identity);
        await RunAsync(identity, "suspend", account.Email!);
        await CorrectEmailAsync(identity, account.Email!, NewEmail());
        await SendAsync(identity);

        // Also once the link ran out and the sweep came by.
        time.Advance(AccountToken.LifetimeOf(TokenPurpose.EmailChange) + TimeSpan.FromHours(1));
        identity.Services.GetRequiredService<AccountSweep>().Sweep();

        Assert.Equal(
            (AccountCommand.Unknown, "still suspended, a new address waits"),
            await RunAsync(identity, ["account", "unsuspend", AccountCommand.NewPasswordOption], $"{account.Email}\n"));

        var kept = Find(identity, account.Id)!;
        Assert.NotNull(kept.SuspendedAt);
        Assert.Equal(account.PasswordHash, kept.PasswordHash);
    }

    [Fact]
    public async Task Deletion_StillWorks_ByCommandAndFromTheList()
    {
        await using var identity = NewIdentity();
        var (first, second) = (await AddAsync(identity), await AddAsync(identity));
        await RunAsync(identity, "suspend", first.Email!);
        await RunAsync(identity, "suspend", second.Email!);

        Assert.Equal(AccountCommand.Ok, await AccountCommand.RunAsync(
            identity.Services, ["account", "delete", first.Email!], TextReader.Null, TextWriter.Null, TextWriter.Null));
        await DeletionLists.RepeatAsync(
            identity.Services, DeletionLists.Of(("user", DeletedUser.HashOf($"{second.Id:D}"), DateTime.UtcNow, null)));

        Assert.Null(Find(identity, first.Id));
        Assert.Null(Find(identity, second.Id));
    }

    [Fact]
    public async Task Command_SaysWhatHappened_AndLogsTheIdOnly()
    {
        await using var identity = NewIdentity();
        var account = await AddAsync(identity);
        var team = $"team{Guid.NewGuid():N}"[..20];
        await identity.SetAccountAsync(team, Password);

        Assert.Equal((AccountCommand.Ok, "not suspended"), await RunAsync(identity, "unsuspend", account.Email!));
        Assert.Equal((AccountCommand.Ok, "suspended"), await RunAsync(identity, "suspend", account.Email!.ToUpperInvariant()));
        Assert.Equal((AccountCommand.Ok, "already suspended"), await RunAsync(identity, "suspend", account.Email!));
        Assert.Equal((AccountCommand.Ok, "suspended"), await RunAsync(identity, "suspend", team));
        using var login = await identity.LoginAsync(team, Password);
        Assert.Equal(HttpStatusCode.BadRequest, login.StatusCode);
        Assert.Equal((AccountCommand.Unknown, "no account"), await RunAsync(identity, "suspend", NewEmail()));
        Assert.Equal(AccountCommand.Invalid, (await RunAsync(identity, "suspend", "")).ExitCode);

        Assert.NotEmpty(identity.Logs.Containing($"The operator ran suspend for account {account.Id}"));
        Assert.Empty(identity.Logs.Containing(account.Email!));
    }

    // Never as argument, it would end up in the shell history.
    [Fact]
    public async Task LoginAsArgument_PrintsTheUsage_AndChangesNothing()
    {
        await using var identity = NewIdentity();
        var account = await AddAsync(identity);
        using var error = new StringWriter();

        var exitCode = await AccountCommand.RunAsync(
            identity.Services, ["account", "suspend", account.Email!], TextReader.Null, TextWriter.Null, error);

        Assert.Equal(AccountCommand.Invalid, exitCode);
        Assert.Contains("account unsuspend [--new-password]", error.ToString(), StringComparison.Ordinal);
        Assert.Null(Find(identity, account.Id)!.SuspendedAt);
    }

    private IdentityFactory NewIdentity(TimeProvider? time = null) => new(connectionString: database.ConnectionString, time: time);

    private static string NewEmail() => $"lena-{Guid.NewGuid():N}@example.org";

    private static async Task<Account> AddAsync(IdentityFactory identity, AccountStatus status = AccountStatus.Active)
    {
        using var scope = identity.Services.CreateScope();
        var now = scope.ServiceProvider.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime;
        var account = Account.CreateUser(
            NewEmail(), "Lernfuchs", status == AccountStatus.AwaitingApproval ? now.Year - 12 : 2000, PasswordHasher.Hash(Password), now);
        account.Consent("terms-1", "privacy-1", now);
        if (status != AccountStatus.Unconfirmed)
        {
            account.Confirm(now);
        }

        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        db.Accounts.Add(account);
        await db.SaveChangesAsync(Cancel);
        return Find(identity, account.Id)!;
    }

    private static async Task RegisterAsync(IdentityFactory identity, string email)
    {
        using var scope = identity.Services.CreateScope();
        var code = (await scope.ServiceProvider.GetRequiredService<InviteService>().CreateAsync(1, Cancel))[0].Code;
        var legal = scope.ServiceProvider.GetRequiredService<LegalVersions>();
        using var response = await identity.CreateClient().PostAsJsonAsync("/accounts", new
        {
            email,
            password = "ein anderes Passwort",
            inviteCode = code,
            pseudonym = "Lernfuchs",
            birthYear = 2000,
            acceptedTermsVersion = legal.Terms,
            acceptedPrivacyVersion = legal.Privacy,
        }, Cancel);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
    }

    // Puts the mail with a link of this kind into the outbox, returns its recipient.
    private static async Task<string> AskAsync(IdentityFactory identity, Account account, TokenPurpose purpose)
    {
        if (purpose == TokenPurpose.EmailChange)
        {
            var email = NewEmail();
            await CorrectEmailAsync(identity, account.Email!, email);
            return email;
        }

        var path = purpose == TokenPurpose.PasswordReset ? "/accounts/password-resets" : "/accounts/confirmations/resend";
        using var response = await identity.CreateClient().PostAsJsonAsync(path, new { email = account.Email }, Cancel);
        return account.Email!;
    }

    private static Task<HttpResponseMessage> UseAsync(IdentityFactory identity, TokenPurpose purpose, string token) =>
        purpose == TokenPurpose.PasswordReset
            ? identity.CreateClient().PostAsJsonAsync(
                "/accounts/password-resets/complete", new { token, password = "ein anderes Passwort" }, Cancel)
            : identity.CreateClient().PostAsJsonAsync("/accounts/confirmations", new { token }, Cancel);

    private static Task<(int ExitCode, string Text)> RunAsync(IdentityFactory identity, string command, string login) =>
        RunAsync(identity, ["account", command], $"{login}\n");

    private static Task<(int ExitCode, string Text)> CorrectEmailAsync(IdentityFactory identity, string login, string email) =>
        RunAsync(identity, ["account", "correct", "email"], $"{login}\n{email}\n");

    private static async Task<(int ExitCode, string Text)> RunAsync(IdentityFactory identity, string[] args, string input)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exitCode = await AccountCommand.RunAsync(identity.Services, args, new StringReader(input), output, error);
        return (exitCode, (output.ToString() + error).Trim());
    }

    private static Task<int> SendAsync(IdentityFactory identity) =>
        identity.Services.GetRequiredService<MailDispatcher>().SendDueAsync(Cancel);

    private static IReadOnlyList<MailMessage> Sent(IdentityFactory identity) =>
        identity.Services.GetRequiredService<RecordingMailSender>().Sent;

    // The token of the newest link this address got.
    private static string LinkOf(IdentityFactory identity, string email) =>
        Uri.UnescapeDataString(Token().Match(
            Sent(identity).Last(mail => mail.To == email && Token().IsMatch(mail.Body)).Body).Groups[1].Value);

    private static async Task AssertNoLoginAsync(IdentityFactory identity, string login, string password)
    {
        using var response = await identity.LoginAsync(login, password);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    private static async Task<string> TokenAsync(IdentityFactory identity, string login)
    {
        using var response = await identity.LoginAsync(login, Password);
        return (await response.Content.ReadFromJsonAsync<JsonElement>(Cancel)).GetProperty("access_token").GetString()!;
    }

    private static Dictionary<string, object?> Columns(IdentityFactory identity, Guid id) =>
        Query(identity, db =>
        {
            var entry = db.Entry(db.Accounts.Single(account => account.Id == id));
            return entry.Properties.ToDictionary(property => property.Metadata.Name, property => property.CurrentValue);
        });

    private static Account? Find(IdentityFactory identity, Guid id) =>
        Query(identity, db => db.Accounts.AsNoTracking().SingleOrDefault(account => account.Id == id));

    private static T Query<T>(IdentityFactory identity, Func<IdentityDbContext, T> query)
    {
        using var scope = identity.Services.CreateScope();
        return query(scope.ServiceProvider.GetRequiredService<IdentityDbContext>());
    }

    [GeneratedRegex(@"#t=(\S+)")]
    private static partial Regex Token();
}