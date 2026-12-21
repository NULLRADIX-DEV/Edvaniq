using System.Collections.Concurrent;
using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

using Edvaniq.Services.Identity.Application;
using Edvaniq.Services.Identity.Domain;
using Edvaniq.Services.Identity.Infrastructure;
using Edvaniq.Services.Identity.Infrastructure.Mail;
using Edvaniq.Testing;

using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Edvaniq.Services.Identity.IntegrationTests;

// #265: the account flows against misuse, where the tests of each flow leave a gap.
public sealed partial class AccountSecurityTests(IdentityDatabase database) : IClassFixture<IdentityDatabase>
{
    private const string Password = "ein langes Passwort";
    private const string Legal = "vorlaeufig-1";
    private const string ConfirmationSubject = "Bestätige deine E-Mail-Adresse";
    private const string ResetSubject = "Neues Passwort für Edvaniq";

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public static TheoryData<string, string> Tamperings() => new MatrixTheoryData<string, string>(
        ["confirmation", "reset"], ["one character changed", "one character short", "one character more", "case swapped"]);

    [Theory]
    [MemberData(nameof(Tamperings))]
    public async Task TamperedLink_IsRefused_AndTheRealOneStillWorks(string flow, string change)
    {
        await using var identity = new IdentityFactory(connectionString: database.ConnectionString);
        var (token, use) = flow == "confirmation" ? await ConfirmationLinkAsync(identity) : await ResetLinkAsync(identity);

        using var tampered = await use(Tamper(token, change));
        using var real = await use(token);

        Assert.Equal("token_invalid", await CodeOfAsync(tampered));
        Assert.True(real.IsSuccessStatusCode, $"{real.StatusCode}");
    }

    // The other way round from PasswordResetTests.ConfirmationLink_IsNoResetLink.
    [Fact]
    public async Task ResetLink_IsNoConfirmationLink()
    {
        await using var identity = new IdentityFactory(connectionString: database.ConnectionString);
        var (token, _) = await ResetLinkAsync(identity);

        using var response = await identity.CreateClient().PostAsJsonAsync("/accounts/confirmations", new { token }, Cancel);

        Assert.Equal("token_invalid", await CodeOfAsync(response));
    }

    // Each forgery tries to change another account's password with the attacker's own login.
    [Theory]
    [InlineData("unsigned")]
    [InlineData("subject changed")]
    [InlineData("signed with the public key")]
    public async Task ForgedUserToken_ChangesNoPassword(string forgery)
    {
        await using var identity = new IdentityFactory(connectionString: database.ConnectionString);
        var attacker = await AddUserAsync(identity, AccountStatus.Active);
        var victim = await AddUserAsync(identity, AccountStatus.Active);
        var own = await LoginTokenAsync(identity, attacker);
        var victimId = (await FindAsync(identity, victim)).Id.ToString();
        var forged = forgery switch
        {
            "unsigned" => TokenForgery.Unsigned(TokenForgery.WithClaim(own, "sub", victimId)),
            "subject changed" => TokenForgery.WithClaim(own, "sub", victimId),
            _ => await SignedWithPublicKeyAsync(identity, TokenForgery.WithClaim(own, "sub", victimId)),
        };

        using var response = await PasswordChangeTests.ClientWith(identity, forged)
            .PostAsJsonAsync("/accounts/password", new { currentPassword = Password, newPassword = NewPassword() }, Cancel);
        using var login = await identity.LoginAsync(victim, Password);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
    }

    // Status, headers and body, whatever the account behind the address.
    [Fact]
    public async Task AnonymousAccountRoutes_AnswerAlike()
    {
        await using var identity = new IdentityFactory(connectionString: database.ConnectionString);
        string[] addresses =
        [
            $"nobody-{Guid.NewGuid():N}@example.org",
            await AddUserAsync(identity, AccountStatus.Active),
            await AddUserAsync(identity, AccountStatus.Unconfirmed),
            await AddUserAsync(identity, AccountStatus.AwaitingApproval),
        ];

        foreach (var (route, send) in new (string, Func<string, Task<HttpResponseMessage>>)[]
        {
            ("login", email => identity.LoginAsync(email, "not the password")),
            ("reset", email => identity.CreateClient().PostAsJsonAsync("/accounts/password-resets", new { email }, Cancel)),
            ("resend", email => identity.CreateClient().PostAsJsonAsync("/accounts/confirmations/resend", new { email }, Cancel)),
            ("register", async email => await RegisterAsync(identity, email)),
        })
        {
            var answers = new List<string>();
            foreach (var email in addresses)
            {
                using var response = await send(email);
                answers.Add(await FingerprintAsync(response));
            }

            Assert.True(answers.Distinct().Count() == 1, $"{route} answers differ:\n{string.Join("\n---\n", answers)}");
        }
    }

    // Counts statements, not time: any address runs the same queries, only a mail adds its insert
    [Theory]
    [InlineData("/accounts/password-resets", AccountStatus.Active)]
    [InlineData("/accounts/confirmations/resend", AccountStatus.Unconfirmed)]
    public async Task MailRequest_RunsTheSameQueries_ForAnyAddress(string path, AccountStatus status)
    {
        var commands = new CommandLog();
        await using var identity = new IdentityFactory(
            connectionString: database.ConnectionString,
            configureServices: services => commands.AddTo(services));
        var known = await AddUserAsync(identity, status);
        var waiting = await AddUserAsync(identity, status);
        await SendAsync(identity, path, waiting);

        var unknown = await StatementsAsync(identity, commands, path, $"nobody-{Guid.NewGuid():N}@example.org");
        var mailed = await StatementsAsync(identity, commands, path, known);
        var refused = await StatementsAsync(identity, commands, path, waiting);

        Assert.Equal(unknown, mailed.Where(statement => !IsInsert(statement)));
        Assert.Contains(mailed, IsInsert);
        Assert.DoesNotContain(unknown, IsInsert);
        Assert.Equal(unknown, refused);
    }

    // The checks of the watch, with a secret of each kind it learns about put into the log on purpose.
    [Theory]
    [InlineData("password")]
    [InlineData("access token")]
    [InlineData("reset link")]
    public async Task SecretWatch_FailsTheTest_AndMasksTheSecret(string kind)
    {
        var identity = new IdentityFactory(connectionString: database.ConnectionString);
        var email = await AddUserAsync(identity, AccountStatus.Active);
        var secret = kind switch
        {
            "password" => await LoginWithAsync(identity, email),
            "access token" => await LoginTokenAsync(identity, email),
            _ => (await ResetLinkAsync(identity, email)).Token,
        };
        identity.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Probe").LogDebug("Leaked {Value}", secret);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => identity.DisposeAsync().AsTask());

        Assert.Contains(SecretWatch.Mask(secret), error.Message, StringComparison.Ordinal);
        Assert.Contains("Probe", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(secret, error.Message, StringComparison.OrdinalIgnoreCase);
    }

    private static string Tamper(string token, string change)
    {
        var last = token[^1] == 'A' ? 'B' : 'A';
        return change switch
        {
            "one character changed" => token[..^1] + last,
            "one character short" => token[..^1],
            "one character more" => token + last,
            _ => new string([.. token.Select(c => char.IsUpper(c) ? char.ToLowerInvariant(c) : char.ToUpperInvariant(c))]),
        };
    }

    private static async Task<(string Token, Func<string, Task<HttpResponseMessage>> Use)> ConfirmationLinkAsync(IdentityFactory identity)
    {
        var email = $"confirm-{Guid.NewGuid():N}@example.org";
        using var registered = await RegisterAsync(identity, email);
        Assert.Equal(HttpStatusCode.Accepted, registered.StatusCode);
        var token = Assert.Single(await SentTokensAsync(identity, email, ConfirmationSubject));
        return (token, value => identity.CreateClient().PostAsJsonAsync("/accounts/confirmations", new { token = value }, Cancel));
    }

    private static async Task<(string Token, Func<string, Task<HttpResponseMessage>> Use)> ResetLinkAsync(IdentityFactory identity) =>
        await ResetLinkAsync(identity, await AddUserAsync(identity, AccountStatus.Active));

    private static async Task<(string Token, Func<string, Task<HttpResponseMessage>> Use)> ResetLinkAsync(IdentityFactory identity, string email)
    {
        using var requested = await SendAsync(identity, "/accounts/password-resets", email);
        var token = Assert.Single(await SentTokensAsync(identity, email, ResetSubject));
        return (token, value => identity.CreateClient()
            .PostAsJsonAsync("/accounts/password-resets/complete", new { token = value, password = NewPassword() }, Cancel));
    }

    private static Task<HttpResponseMessage> SendAsync(IdentityFactory identity, string path, string email) =>
        identity.CreateClient().PostAsJsonAsync(path, new { email }, Cancel);

    private static async Task<List<string>> StatementsAsync(IdentityFactory identity, CommandLog commands, string path, string email)
    {
        commands.Clear();
        using var response = await SendAsync(identity, path, email);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        return commands.Of(path);
    }

    private static bool IsInsert(string statement) => statement.TrimStart().StartsWith("INSERT", StringComparison.OrdinalIgnoreCase);

    private static async Task<HttpResponseMessage> RegisterAsync(IdentityFactory identity, string email)
    {
        string code;
        using (var scope = identity.Services.CreateScope())
        {
            code = (await scope.ServiceProvider.GetRequiredService<InviteService>().CreateAsync(1, Cancel))[0].Code;
        }

        return await identity.CreateClient().PostAsJsonAsync(
            "/accounts",
            new { email, password = Password, inviteCode = code, pseudonym = "Lernfuchs", birthYear = 2005, acceptedTermsVersion = Legal, acceptedPrivacyVersion = Legal },
            Cancel);
    }

    private static async Task<string> AddUserAsync(IdentityFactory identity, AccountStatus status)
    {
        var email = $"user-{Guid.NewGuid():N}@example.org";
        using var scope = identity.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var account = Account.CreateUser(email, "Lernfuchs", 2005, PasswordHasher.Hash(Password), DateTime.UtcNow);
        db.Accounts.Add(account);
        await db.SaveChangesAsync(Cancel);
        await db.Accounts.Where(item => item.Id == account.Id)
            .ExecuteUpdateAsync(set => set.SetProperty(item => item.Status, status), Cancel);
        return email;
    }

    private static async Task<Account> FindAsync(IdentityFactory identity, string email)
    {
        using var scope = identity.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<IdentityDbContext>().Accounts.AsNoTracking()
            .SingleAsync(account => account.Email == email, Cancel);
    }

    // Logs in so the watch sees the password, and returns it.
    private static async Task<string> LoginWithAsync(IdentityFactory identity, string email)
    {
        using var response = await identity.LoginAsync(email, Password);
        response.EnsureSuccessStatusCode();
        return Password;
    }

    private static async Task<string> LoginTokenAsync(IdentityFactory identity, string email)
    {
        using var response = await identity.LoginAsync(email, Password);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonElement>(Cancel)).GetProperty("access_token").GetString()!;
    }

    private static async Task<string> SignedWithPublicKeyAsync(IdentityFactory identity, string token)
    {
        var keys = await identity.CreateClient().GetFromJsonAsync<JsonElement>("/.well-known/jwks", Cancel);
        var key = keys.GetProperty("keys")[0];
        using var ecdsa = ECDsa.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            Q = new ECPoint
            {
                X = Microsoft.IdentityModel.Tokens.Base64UrlEncoder.DecodeBytes(key.GetProperty("x").GetString()),
                Y = Microsoft.IdentityModel.Tokens.Base64UrlEncoder.DecodeBytes(key.GetProperty("y").GetString()),
            },
        });
        return TokenForgery.SignedWithPublicKey(token, ecdsa.ExportSubjectPublicKeyInfo(), key.GetProperty("kid").GetString());
    }

    private static async Task<List<string>> SentTokensAsync(IdentityFactory identity, string email, string subject)
    {
        await identity.Services.GetRequiredService<MailDispatcher>().SendDueAsync(Cancel);
        return [.. identity.Services.GetRequiredService<RecordingMailSender>().Sent
            .Where(mail => mail.To == email.ToLowerInvariant() && mail.Subject == subject)
            .Select(mail => Uri.UnescapeDataString(LinkToken().Match(mail.Body).Groups[1].Value))];
    }

    private static async Task<string?> CodeOfAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>(Cancel)).GetProperty("code").GetString();
    }

    private static async Task<string> FingerprintAsync(HttpResponseMessage response)
    {
        var headers = response.Headers.Concat(response.Content.Headers)
            .Where(header => header.Key != "Date")
            .OrderBy(header => header.Key, StringComparer.Ordinal)
            .Select(header => $"{header.Key}: {string.Join(",", header.Value)}");
        var body = TraceId().Replace(await response.Content.ReadAsStringAsync(Cancel), "");
        return $"{(int)response.StatusCode}\n{string.Join("\n", headers)}\n{body}";
    }

    private static string NewPassword() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(18));

    [GeneratedRegex(@"#t=(\S+)")]
    private static partial Regex LinkToken();

    [GeneratedRegex(@"""traceId"":""[^""]*""")]
    private static partial Regex TraceId();

    // The SQL each request runs, by path.
    private sealed class CommandLog : DbCommandInterceptor
    {
        private readonly ConcurrentQueue<(string Path, string Text)> commands = new();
        private IHttpContextAccessor? requests;

        public void AddTo(IServiceCollection services)
        {
            services.AddHttpContextAccessor();
            services.ConfigureDbContext<IdentityDbContext>((provider, options) =>
            {
                requests = provider.GetRequiredService<IHttpContextAccessor>();
                options.AddInterceptors(this);
            });
        }

        public void Clear() => commands.Clear();

        public List<string> Of(string path) => [.. commands.Where(command => command.Path == path).Select(command => command.Text)];

        public override InterceptionResult<DbDataReader> ReaderExecuting(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            Record(command);
            return result;
        }

        public override InterceptionResult<int> NonQueryExecuting(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result)
        {
            Record(command);
            return result;
        }

        public override InterceptionResult<object> ScalarExecuting(
            DbCommand command, CommandEventData eventData, InterceptionResult<object> result)
        {
            Record(command);
            return result;
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Record(command);
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Record(command);
            return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
        }

        public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<object> result, CancellationToken cancellationToken = default)
        {
            Record(command);
            return base.ScalarExecutingAsync(command, eventData, result, cancellationToken);
        }

        private void Record(DbCommand command)
        {
            if (requests?.HttpContext?.Request.Path.Value is { } path)
            {
                commands.Enqueue((path, command.CommandText));
            }
        }
    }
}