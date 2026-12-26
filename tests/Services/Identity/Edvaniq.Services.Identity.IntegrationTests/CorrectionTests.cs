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

// #1278: the operator corrects address, pseudonym or year of birth, the account keeps its id.
public sealed partial class CorrectionTests(IdentityDatabase database) : IClassFixture<IdentityDatabase>
{
    private const string Password = "ein langes Passwort";

    private const string ChangeSubject = "Bestätige deine neue E-Mail-Adresse";

    private const string NoticeSubject = "Deine E-Mail-Adresse soll geändert werden";

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task NewAddress_CountsOnlyAfterItsLink_AndTheAccountStaysTheSame()
    {
        await using var identity = NewIdentity();
        var account = await AddAsync(identity);
        var email = NewEmail();

        Assert.Equal((AccountCommand.Ok, "waits for confirmation"), await CorrectAsync(identity, "email", account.Email!, email.ToUpperInvariant()));
        var token = await LinkAsync(identity, email);
        await AssertLoginAsync(identity, account.Email!, works: true);
        await AssertLoginAsync(identity, email, works: false);

        using (var confirmed = await ConfirmAsync(identity, token))
        {
            Assert.Equal(HttpStatusCode.NoContent, confirmed.StatusCode);
        }

        await AssertLoginAsync(identity, account.Email!, works: false);
        await AssertLoginAsync(identity, email, works: true);
        var changed = Find(identity, account.Id)!;
        Assert.Equal((email, null, "Lernfuchs", (int?)2000), (changed.Email, changed.PendingEmail, changed.Pseudonym, changed.BirthYear));
        Assert.Equal((account.Status, account.CreatedAt, account.TermsVersion), (changed.Status, changed.CreatedAt, changed.TermsVersion));
        Assert.False(Query(identity, db => db.Set<OutboxMessage>().Any(message => message.Payload.Contains(account.Id.ToString()))));
        using var again = await ConfirmAsync(identity, token);
        await AssertRefusedAsync(again, "token_used");
    }

    // The old address hears of the change, but not the new address.
    [Fact]
    public async Task OldAddress_GetsANotice_WithoutTheNewOne()
    {
        await using var identity = NewIdentity();
        var account = await AddAsync(identity);
        var email = NewEmail();

        await CorrectAsync(identity, "email", account.Email!, email);
        await SendAsync(identity);

        var notice = Assert.Single(Sent(identity), mail => mail.To == account.Email);
        Assert.Equal(NoticeSubject, notice.Subject);
        Assert.DoesNotContain(email, notice.Body, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(ChangeSubject, Assert.Single(Sent(identity), mail => mail.To == email).Subject);
    }

    // Nobody can confirm the change before the old address heard of it.
    [Fact]
    public async Task LinkWaits_UntilTheNoticeIsOut()
    {
        var time = new TestTime();
        await using var identity = NewIdentity(time);
        var account = await AddAsync(identity);
        var email = NewEmail();
        await CorrectAsync(identity, "email", account.Email!, email);
        var sender = identity.Services.GetRequiredService<RecordingMailSender>();
        sender.Outage = true;
        await SendAsync(identity);

        sender.Outage = false;
        await SendAsync(identity);
        Assert.DoesNotContain(Sent(identity), mail => mail.To == email || mail.To == account.Email);

        time.Advance(OutgoingMail.RetryDelays[0]);
        await SendAsync(identity);
        Assert.Equal(
            [account.Email, email], Sent(identity).Select(mail => mail.To).Where(to => to == email || to == account.Email));
    }

    // The old mailbox is gone, the change must work all the same.
    [Fact]
    public async Task RefusedNotice_DoesNotHoldTheLinkBack()
    {
        await using var identity = NewIdentity();
        var account = await AddAsync(identity);
        var email = NewEmail();
        identity.Services.GetRequiredService<RecordingMailSender>().Refuses = account.Email;
        await CorrectAsync(identity, "email", account.Email!, email);

        using var response = await ConfirmAsync(identity, await LinkAsync(identity, email));

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Empty(identity.Logs.Containing(account.Email!, email));
    }

    // A link to a new password lies in the old mailbox, it must not open the account anymore.
    [Fact]
    public async Task ResetLinkOfTheOldAddress_IsVoid_OnceTheNewOneCounts()
    {
        await using var identity = NewIdentity();
        var account = await AddAsync(identity);
        using (await identity.CreateClient().PostAsJsonAsync("/accounts/password-resets", new { email = account.Email }, Cancel))
        {
        }

        await SendAsync(identity);
        var reset = TokenOf(Assert.Single(Sent(identity), mail => mail.To == account.Email));
        var email = NewEmail();
        await CorrectAsync(identity, "email", account.Email!, email);
        using (await ConfirmAsync(identity, await LinkAsync(identity, email)))
        {
        }

        using var response = await identity.CreateClient().PostAsJsonAsync(
            "/accounts/password-resets/complete", new { token = reset, password = "ein anderes Passwort" }, Cancel);

        await AssertRefusedAsync(response, "token_used");
        await AssertLoginAsync(identity, email, works: true);
    }

    [Fact]
    public async Task AddressOfAnotherAccount_IsRefused_AndNobodyGetsAMail()
    {
        await using var identity = NewIdentity();
        var account = await AddAsync(identity);
        var other = await AddAsync(identity);

        Assert.Equal((AccountCommand.Unknown, "address in use"), await CorrectAsync(identity, "email", account.Email!, other.Email!));
        await SendAsync(identity);

        Assert.Null(Find(identity, account.Id)!.PendingEmail);
        Assert.DoesNotContain(Sent(identity), mail => mail.To == account.Email || mail.To == other.Email);
    }

    // Taken between command and click: the link does nothing and the account keeps its address.
    [Fact]
    public async Task AddressTakenBeforeTheClick_LeavesTheAccountAsItWas()
    {
        await using var identity = NewIdentity();
        var account = await AddAsync(identity);
        var email = NewEmail();
        await CorrectAsync(identity, "email", account.Email!, email);
        var token = await LinkAsync(identity, email);
        await AddAsync(identity, email);

        using var response = await ConfirmAsync(identity, token);

        await AssertRefusedAsync(response, "token_invalid");
        Assert.Equal(account.Email, Find(identity, account.Id)!.Email);
    }

    // Like at registration, an account nobody confirmed doesn't hold the address.
    [Fact]
    public async Task UnconfirmedAccountWithTheAddress_GivesWay()
    {
        await using var identity = NewIdentity();
        var account = await AddAsync(identity);
        var email = NewEmail();
        var unconfirmed = await AddAsync(identity, email, confirmed: false);

        Assert.Equal(AccountCommand.Ok, (await CorrectAsync(identity, "email", account.Email!, email)).ExitCode);
        using var response = await ConfirmAsync(identity, await LinkAsync(identity, email));

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(email, Find(identity, account.Id)!.Email);
        Assert.Null(Find(identity, unconfirmed.Id));
    }

    // The unique index decides, the loser keeps its old address and the log names none.
    [Fact]
    public async Task TwoAccounts_TakingOneAddressAtOnce_OnlyOneGetsIt()
    {
        await using var identity = NewIdentity();
        var email = NewEmail();
        var accounts = new List<Account>();
        for (var i = 0; i < 2; i++)
        {
            accounts.Add(await AddAsync(identity));
            await CorrectAsync(identity, "email", accounts[i].Email!, email);
        }

        await SendAsync(identity);
        var tokens = Sent(identity).Where(mail => mail.To == email).Select(TokenOf).ToList();
        Assert.Equal(2, tokens.Count);
        var responses = await Task.WhenAll(tokens.Select(token => ConfirmAsync(identity, token)));

        Assert.Single(responses, response => response.StatusCode == HttpStatusCode.NoContent);
        await AssertRefusedAsync(Assert.Single(responses, response => response.StatusCode != HttpStatusCode.NoContent), "token_invalid");
        Assert.Equal(
            new[] { email, accounts.Single(account => Find(identity, account.Id)!.Email != email).Email }.Order(),
            accounts.Select(account => Find(identity, account.Id)!.Email).Order());
        Assert.Empty(identity.Logs.Containing([email, .. accounts.Select(account => account.Email!)]));
        foreach (var response in responses)
        {
            response.Dispose();
        }
    }

    // A second correction counts alone, and the current address takes the change back.
    [Fact]
    public async Task LaterCorrection_VoidsTheLinkBefore_AndTheCurrentAddressWithdraws()
    {
        await using var identity = NewIdentity();
        var account = await AddAsync(identity);
        var (first, second) = (NewEmail(), NewEmail());
        await CorrectAsync(identity, "email", account.Email!, first);
        var firstToken = await LinkAsync(identity, first);

        await CorrectAsync(identity, "email", account.Email!, second);
        using (var old = await ConfirmAsync(identity, firstToken))
        {
            await AssertRefusedAsync(old, "token_used");
        }

        var secondToken = await LinkAsync(identity, second);
        Assert.Equal(
            (AccountCommand.Ok, "kept, no new address waits"), await CorrectAsync(identity, "email", account.Email!, account.Email!));
        using var withdrawn = await ConfirmAsync(identity, secondToken);

        await AssertRefusedAsync(withdrawn, "token_used");
        var kept = Find(identity, account.Id)!;
        Assert.Equal((account.Email, null), (kept.Email, kept.PendingEmail));
    }

    // A waiting mail goes to the newest address, and nowhere once the change is withdrawn.
    [Fact]
    public async Task WaitingMail_FollowsTheNewestAddress()
    {
        await using var identity = NewIdentity();
        var account = await AddAsync(identity);
        var (first, second) = (NewEmail(), NewEmail());
        await CorrectAsync(identity, "email", account.Email!, first);
        await CorrectAsync(identity, "email", account.Email!, second);
        await SendAsync(identity);

        Assert.DoesNotContain(Sent(identity), mail => mail.To == first);
        Assert.Single(Sent(identity), mail => mail.To == second);

        var third = NewEmail();
        await CorrectAsync(identity, "email", account.Email!, third);
        await CorrectAsync(identity, "email", account.Email!, account.Email!);
        await SendAsync(identity);

        Assert.DoesNotContain(Sent(identity), mail => mail.To == third);
        Assert.False(Query(identity, db => db.OutgoingMails.Any(mail => mail.AccountId == account.Id && mail.SentAt == null)));
    }

    // Nobody clicked: the new address is dropped, and the link says where to get another one.
    [Fact]
    public async Task ExpiredLink_IsRefused_AndTheNewAddressIsForgotten()
    {
        var time = new TestTime();
        await using var identity = NewIdentity(time);
        var account = await AddAsync(identity);
        var email = NewEmail();
        await CorrectAsync(identity, "email", account.Email!, email);
        var sweep = identity.Services.GetRequiredService<AccountSweep>();
        sweep.Sweep();
        Assert.Equal(email, Find(identity, account.Id)!.PendingEmail);

        var token = await LinkAsync(identity, email);
        sweep.Sweep();
        Assert.Equal(email, Find(identity, account.Id)!.PendingEmail);

        time.Advance(AccountToken.LifetimeOf(TokenPurpose.EmailChange));
        sweep.Sweep();

        Assert.Null(Find(identity, account.Id)!.PendingEmail);
        using var response = await ConfirmAsync(identity, token);
        var problem = await AssertRefusedAsync(response, "token_expired");
        Assert.Contains("Edvaniq-Team", problem.GetProperty("title").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task DeletedAccount_LeavesALinkWithoutEffect()
    {
        await using var identity = NewIdentity();
        var account = await AddAsync(identity);
        var email = NewEmail();
        await CorrectAsync(identity, "email", account.Email!, email);
        var token = await LinkAsync(identity, email);
        await RunAsync(identity, "", "delete", account.Email!);

        using var response = await ConfirmAsync(identity, token);

        await AssertRefusedAsync(response, "token_invalid");
        Assert.False(Query(identity, db => db.Accounts.Any(item => item.Email == email)));
    }

    // A typo at registration: the right address confirms the account, the wrong one hears nothing.
    [Fact]
    public async Task UnconfirmedAccount_IsConfirmedByTheNewAddress()
    {
        await using var identity = NewIdentity();
        var account = await AddAsync(identity, confirmed: false);
        var email = NewEmail();

        await CorrectAsync(identity, "email", account.Email!, email);
        using (await ConfirmAsync(identity, await LinkAsync(identity, email)))
        {
        }

        Assert.DoesNotContain(Sent(identity), mail => mail.To == account.Email);
        await AssertLoginAsync(identity, email, works: true);
    }

    [Fact]
    public async Task Pseudonym_ChangesAtOnce_AndNothingElse()
    {
        await using var identity = NewIdentity();
        var account = await AddAsync(identity);

        Assert.Equal((AccountCommand.Ok, "corrected"), await CorrectAsync(identity, "pseudonym", account.Email!, "  Schlauer   Füchs "));

        var changed = Find(identity, account.Id)!;
        Assert.Equal(("Schlauer Füchs", account.Email, account.BirthYear), (changed.Pseudonym, changed.Email, changed.BirthYear));
        using var profile = await ProfileAsync(identity, await TokenAsync(identity, account.Email!));
        Assert.Equal("Schlauer Füchs", (await profile.Content.ReadFromJsonAsync<JsonElement>(Cancel)).GetProperty("name").GetString());
    }

    // A minor now: no new login until the approval, a running one ends within the hour.
    [Fact]
    public async Task BirthYearOfAMinor_WaitsForApproval_AndRunningLoginsEnd()
    {
        var time = new TestTime();
        await using var identity = NewIdentity(time);
        var account = await AddAsync(identity);
        var token = await TokenAsync(identity, account.Email!);
        var minor = time.GetUtcNow().Year - AccountProfile.AgeOfMajority + 1;

        Assert.Equal(
            (AccountCommand.Ok, "corrected, waits for approval"),
            await CorrectAsync(identity, "birthyear", account.Email!, $"{minor}"));

        using (var refused = await identity.LoginAsync(account.Email!, Password))
        {
            Assert.Equal("awaiting_approval", (await refused.Content.ReadFromJsonAsync<JsonElement>(Cancel)).GetProperty("reason").GetString());
        }

        var now = time.GetUtcNow().UtcDateTime;
        Assert.InRange(new JsonWebToken(token).ValidTo, now, now.AddHours(1));
        Assert.Contains(account.Email!, (await RunAsync(identity, "", "pending")).Text, StringComparison.Ordinal);
        Assert.Equal("approved", (await RunAsync(identity, "", "approve", account.Email!)).Text);
        await AssertLoginAsync(identity, account.Email!, works: true);
    }

    [Fact]
    public async Task BirthYearOfAnAdult_OpensAWaitingAccount()
    {
        await using var identity = NewIdentity();
        var account = await AddAsync(identity, birthYear: DateTime.UtcNow.Year - 12);
        await AssertLoginAsync(identity, account.Email!, works: false);

        Assert.Equal((AccountCommand.Ok, "corrected"), await CorrectAsync(identity, "birthyear", account.Email!, "2000"));

        await AssertLoginAsync(identity, account.Email!, works: true);
    }

    [Fact]
    public async Task YearBelowTheMinimumAge_HasItsOwnRefusal()
    {
        await using var identity = NewIdentity();
        var account = await AddAsync(identity);

        var (exitCode, text) = await CorrectAsync(identity, "birthyear", account.Email!, $"{DateTime.UtcNow.Year - AccountProfile.MinAge + 1}");

        Assert.Equal(AccountCommand.Invalid, exitCode);
        Assert.Contains("must be deleted", text, StringComparison.Ordinal);
        Assert.Equal(2000, Find(identity, account.Id)!.BirthYear);
    }

    // Refused values change nothing and never show up on the console.
    [Theory]
    [InlineData("email", "kein-at")]
    [InlineData("email", "umläut@example.org")]
    [InlineData("pseudonym", "x!")]
    [InlineData("birthyear", "1802")]
    [InlineData("birthyear", "zweitausend")]
    public async Task InvalidValue_ChangesNothing(string field, string value)
    {
        await using var identity = NewIdentity();
        var account = await AddAsync(identity);

        var (exitCode, text) = await CorrectAsync(identity, field, account.Email!, value);

        Assert.Equal(AccountCommand.Invalid, exitCode);
        Assert.DoesNotContain(value, text, StringComparison.Ordinal);
        var kept = Find(identity, account.Id)!;
        Assert.Equal((account.Email, null, "Lernfuchs", (int?)2000), (kept.Email, kept.PendingEmail, kept.Pseudonym, kept.BirthYear));
    }

    [Theory]
    [InlineData("email", "new@example.org")]
    [InlineData("pseudonym", "Lernfuchs")]
    [InlineData("birthyear", "2000")]
    public async Task UnknownAddress_IsNoAccount(string field, string value)
    {
        await using var identity = NewIdentity();

        Assert.Equal((AccountCommand.Unknown, "no account"), await CorrectAsync(identity, field, NewEmail(), value));
    }

    [Theory]
    [InlineData("a@example.org\n", "email")]
    [InlineData("", "pseudonym")]
    [InlineData("a@example.org\nb@example.org\n", "name")]
    [InlineData("a@example.org\nb@example.org\n", "email", "b@example.org")]
    public async Task IncompleteOrUnknownInput_PrintsTheUsage(string input, params string[] args)
    {
        await using var identity = NewIdentity();

        var (exitCode, text) = await RunAsync(identity, input, ["correct", .. args]);

        Assert.Equal(AccountCommand.Invalid, exitCode);
        Assert.Contains("account correct email|pseudonym|birthyear", text, StringComparison.Ordinal);
    }

    // The log names the account by id and the field, never a value.
    [Fact]
    public async Task Log_NamesNoValue()
    {
        await using var identity = NewIdentity();
        var account = await AddAsync(identity);
        var email = NewEmail();

        await CorrectAsync(identity, "email", account.Email!, email);
        using (await ConfirmAsync(identity, await LinkAsync(identity, email)))
        {
        }

        await CorrectAsync(identity, "pseudonym", email, "Geheimfuchs");
        await CorrectAsync(identity, "birthyear", email, "1987");

        Assert.Empty(identity.Logs.Containing(account.Email!, email, "Geheimfuchs"));
        Assert.NotEmpty(identity.Logs.Containing($"The operator corrected birthyear of account {account.Id}"));
    }

    private IdentityFactory NewIdentity(TimeProvider? time = null) => new(connectionString: database.ConnectionString, time: time);

    private static string NewEmail() => $"lena-{Guid.NewGuid():N}@example.org";

    private static async Task<Account> AddAsync(
        IdentityFactory identity, string? email = null, int birthYear = 2000, bool confirmed = true)
    {
        using var scope = identity.Services.CreateScope();
        var now = scope.ServiceProvider.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime;
        var account = Account.CreateUser(email ?? NewEmail(), "Lernfuchs", birthYear, PasswordHasher.Hash(Password), now);
        account.Consent("terms-1", "privacy-1", now);
        if (confirmed)
        {
            account.Confirm(now);
        }

        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        db.Accounts.Add(account);
        await db.SaveChangesAsync(Cancel);
        return Find(identity, account.Id)!;
    }

    private static Task<(int ExitCode, string Text)> CorrectAsync(IdentityFactory identity, string field, string login, string value) =>
        RunAsync(identity, $"{login}\n{value}\n", "correct", field);

    private static async Task<(int ExitCode, string Text)> RunAsync(IdentityFactory identity, string input, params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exitCode = await AccountCommand.RunAsync(identity.Services, ["account", .. args], new StringReader(input), output, error);
        return (exitCode, (output.ToString() + error).Trim());
    }

    private static Task<int> SendAsync(IdentityFactory identity) =>
        identity.Services.GetRequiredService<MailDispatcher>().SendDueAsync(Cancel);

    private static IReadOnlyList<MailMessage> Sent(IdentityFactory identity) =>
        identity.Services.GetRequiredService<RecordingMailSender>().Sent;

    // Sends what is due, then the token of the link the new address got.
    private static async Task<string> LinkAsync(IdentityFactory identity, string email)
    {
        await SendAsync(identity);
        return TokenOf(Assert.Single(Sent(identity), mail => mail.To == email && mail.Subject == ChangeSubject));
    }

    private static string TokenOf(MailMessage mail) => Uri.UnescapeDataString(Token().Match(mail.Body).Groups[1].Value);

    private static Task<HttpResponseMessage> ConfirmAsync(IdentityFactory identity, string token) =>
        identity.CreateClient().PostAsJsonAsync("/accounts/confirmations", new { token }, Cancel);

    private static async Task<JsonElement> AssertRefusedAsync(HttpResponseMessage response, string refusal)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(Cancel);
        Assert.Equal(refusal, problem.GetProperty("code").GetString());
        return problem;
    }

    private static async Task AssertLoginAsync(IdentityFactory identity, string email, bool works)
    {
        using var login = await identity.LoginAsync(email, Password);
        Assert.Equal(works ? HttpStatusCode.OK : HttpStatusCode.BadRequest, login.StatusCode);
    }

    private static async Task<string> TokenAsync(IdentityFactory identity, string email)
    {
        using var login = await identity.LoginAsync(email, Password);
        return (await login.Content.ReadFromJsonAsync<JsonElement>(Cancel)).GetProperty("access_token").GetString()!;
    }

    private static async Task<HttpResponseMessage> ProfileAsync(IdentityFactory identity, string token)
    {
        var client = identity.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await client.GetAsync("/accounts/me", Cancel);
    }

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