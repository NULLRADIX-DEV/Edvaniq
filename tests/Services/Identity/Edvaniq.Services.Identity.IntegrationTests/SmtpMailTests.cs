using System.Text;
using System.Text.RegularExpressions;

using Edvaniq.Services.Identity.Application;
using Edvaniq.Services.Identity.Domain;
using Edvaniq.Services.Identity.Infrastructure;
using Edvaniq.Services.Identity.Infrastructure.Mail;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Services.Identity.IntegrationTests;

// #248: the way from the outbox to a real SMTP conversation, against a server on loopback
public sealed partial class SmtpMailTests(IdentityDatabase database) : IClassFixture<IdentityDatabase>
{
    private const string UserName = "edvaniq@example.org";
    private const string Password = "app-password-of-the-test";

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Mail_ReachesTheServer_WithAWorkingLink()
    {
        await using var server = new FakeSmtpServer();
        await using var identity = Identity(server);
        var account = await QueueAsync(identity);

        await SendAsync(identity);

        Assert.Contains($"RCPT TO:<{account.Email}>", server.Commands);
        Assert.Contains($"MAIL FROM:<{UserName}>", server.Commands);
        Assert.Contains(Convert.ToBase64String(Encoding.ASCII.GetBytes(Password)), server.Commands);
        var mail = Assert.Single(server.Mails);
        Assert.Contains("Auto-Submitted: auto-generated", mail, StringComparison.Ordinal);
        Assert.Matches(@"(?m)^From: ""?Edvaniq""? <edvaniq@example\.org>\r?$", mail);
        Assert.Contains("text/plain; charset=utf-8", mail, StringComparison.OrdinalIgnoreCase);
        var body = Decoded(mail);
        Assert.Contains("Bestätige deine E-Mail-Adresse mit diesem Link", body, StringComparison.Ordinal);
        var token = Uri.UnescapeDataString(Link().Match(body).Groups[1].Value);
        identity.Secrets.Watch(token);
        Assert.Equal(AccountToken.HashOf(token), Assert.Single(await TokensAsync(identity, account)).Hash);
        Assert.NotNull((await MailAsync(identity, account)).SentAt);
    }

    // #1280: only the refusal of the address counts against an unused account
    [Fact]
    public async Task RefusedAddress_IsNotedForADeletionNotice()
    {
        await using var server = new FakeSmtpServer { RefuseRecipient = true };
        await using var identity = Identity(server);
        var other = await QueueAsync(identity);
        var now = DateTime.UtcNow;
        var unused = Account.CreateUser($"user-{Guid.NewGuid():N}@example.org", "Lernfuchs", 1990, "hash", now.AddYears(-1));
        unused.Confirm(now.AddYears(-1));
        using (var scope = identity.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
            (await db.OutgoingMails.SingleAsync(mail => mail.AccountId == other.Id, Cancel)).Sent(now);
            db.Accounts.Add(unused);
            db.OutgoingMails.Add(OutgoingMail.For(unused, MailKind.DeletionNotice, now));
            await db.SaveChangesAsync(Cancel);
        }

        await SendAsync(identity);

        await AssertWaitsAsync(identity, unused, "SmtpException MailboxUnavailable");
        using var after = identity.Services.CreateScope();
        var noted = await after.ServiceProvider.GetRequiredService<IdentityDbContext>().Accounts.AsNoTracking().SingleAsync(item => item.Id == unused.Id, Cancel);
        Assert.Equal((1, (DateTime?)null), (noted.NoticeRefusals, noted.DeletionNoticeAt));
    }

    // The password must never cross an open line
    [Fact]
    public async Task ServerWithoutTls_GetsNoPassword_AndTheMailWaits()
    {
        await using var server = new FakeSmtpServer();
        await using var identity = Identity(server, ("RequireTls", "true"));
        var account = await QueueAsync(identity);

        await SendAsync(identity);

        Assert.NotEmpty(server.Commands);
        Assert.DoesNotContain(server.Commands, command => command.StartsWith("AUTH", StringComparison.OrdinalIgnoreCase));
        Assert.Empty(server.Mails);
        await AssertWaitsAsync(identity, account, "SmtpException");
    }

    [Fact]
    public async Task RefusedLogin_KeepsTheMail_AndLogsNoAddress()
    {
        await using var server = new FakeSmtpServer { RefuseLogin = true };
        await using var identity = Identity(server);
        var account = await QueueAsync(identity);

        await SendAsync(identity);

        Assert.Empty(server.Mails);
        await AssertWaitsAsync(identity, account, "SmtpException, login refused");
    }

    [Fact]
    public async Task MailTakenWithoutAnswer_StillHasAWorkingLink()
    {
        await using var server = new FakeSmtpServer { SilentAfterMail = true };
        await using var identity = Identity(server, ("Timeout", "00:00:02"));
        var account = await QueueAsync(identity);

        await SendAsync(identity).WaitAsync(TimeSpan.FromSeconds(20), Cancel);

        await AssertWaitsAsync(identity, account, "TimeoutException");
        var token = Uri.UnescapeDataString(Link().Match(Decoded(Assert.Single(server.Mails))).Groups[1].Value);
        identity.Secrets.Watch(token);
        var kept = Assert.Single(await TokensAsync(identity, account));
        Assert.Equal(AccountToken.HashOf(token), kept.Hash);
        Assert.Null(kept.UsedAt);
    }

    [Fact]
    public async Task SilentServer_IsGivenUp_AndTheMailWaits()
    {
        await using var server = new FakeSmtpServer { Silent = true };
        await using var identity = Identity(server, ("Timeout", "00:00:01"));
        var account = await QueueAsync(identity);

        await SendAsync(identity).WaitAsync(TimeSpan.FromSeconds(20), Cancel);

        await AssertWaitsAsync(identity, account, "TimeoutException");
    }

    [Theory]
    [InlineData("Host", "", "Host is missing")]
    [InlineData("UserName", "", "UserName is missing")]
    [InlineData("Password", "", "Password is missing")]
    [InlineData("Port", "465", "Port must speak STARTTLS")]
    [InlineData("FromAddress", "nobody", "FromAddress must be a mail address")]
    [InlineData("RequireTls", "false", "RequireTls may only be off")]
    public void WrongSettings_AreRefused_WithoutThePassword(string key, string value, string problem)
    {
        var smtp = new SmtpOptions { Host = "smtp.example.org", UserName = UserName, Password = Password };
        var property = typeof(SmtpOptions).GetProperty(key)!;
        property.SetValue(smtp, Convert.ChangeType(value, property.PropertyType, null));

        var result = Validate(smtp);

        Assert.True(result.Failed);
        Assert.Contains(problem, result.FailureMessage, StringComparison.Ordinal);
        Assert.DoesNotContain(Password, result.FailureMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void HostUserAndPassword_AreEnough() =>
        Assert.True(Validate(new SmtpOptions { Host = "smtp.example.org", UserName = UserName, Password = Password }).Succeeded);

    private static Microsoft.Extensions.Options.ValidateOptionsResult Validate(SmtpOptions smtp) =>
        new MailOptionsValidation().Validate(
            null, new MailOptions { PublicBaseUrl = IdentityFactory.PublicBaseUrl, Provider = MailProvider.Smtp, Smtp = smtp });

    private IdentityFactory Identity(FakeSmtpServer server, params (string Key, string Value)[] more)
    {
        var settings = new Dictionary<string, string?>
        {
            ["Mail:Provider"] = "Smtp",
            ["Mail:Smtp:Host"] = "127.0.0.1",
            ["Mail:Smtp:Port"] = server.Port.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["Mail:Smtp:UserName"] = UserName,
            ["Mail:Smtp:Password"] = Password,
            ["Mail:Smtp:RequireTls"] = "false",
        };
        foreach (var (key, value) in more)
        {
            settings[$"Mail:Smtp:{key}"] = value;
        }

        var identity = new IdentityFactory(settings, connectionString: database.ConnectionString);
        identity.Secrets.Watch(Password);
        return identity;
    }

    // Other tests of the class share the database, their waiting mails would go along
    private static async Task<Account> QueueAsync(IdentityFactory identity)
    {
        using var scope = identity.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        await db.OutgoingMails.ExecuteDeleteAsync(Cancel);
        var account = Account.CreateUser($"user-{Guid.NewGuid():N}@example.org", "Lernfuchs", 2005, "hash", DateTime.UtcNow);
        db.Accounts.Add(account);
        scope.ServiceProvider.GetRequiredService<SystemMails>().Confirmation(account);
        await db.SaveChangesAsync(Cancel);
        return account;
    }

    private static Task<int> SendAsync(IdentityFactory identity) =>
        identity.Services.GetRequiredService<MailDispatcher>().SendDueAsync(Cancel);

    private static async Task AssertWaitsAsync(IdentityFactory identity, Account account, string reason)
    {
        var mail = await MailAsync(identity, account);
        Assert.Null(mail.SentAt);
        Assert.Equal(1, mail.Attempts);
        var lines = string.Join('\n', identity.Logs.Entries.Select(entry => entry.Message));
        Assert.Contains($"failed 1 times ({reason}", lines, StringComparison.Ordinal);
        Assert.DoesNotContain(account.Email!, lines, StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<OutgoingMail> MailAsync(IdentityFactory identity, Account account)
    {
        using var scope = identity.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<IdentityDbContext>().OutgoingMails.AsNoTracking()
            .SingleAsync(mail => mail.AccountId == account.Id, Cancel);
    }

    private static async Task<List<AccountToken>> TokensAsync(IdentityFactory identity, Account account)
    {
        using var scope = identity.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<IdentityDbContext>().AccountTokens.AsNoTracking()
            .Where(token => token.AccountId == account.Id).ToListAsync(Cancel);
    }

    // Undoes quoted-printable
    private static string Decoded(string mail)
    {
        var body = mail[(mail.IndexOf("\r\n\r\n", StringComparison.Ordinal) + 4)..].Replace("=\r\n", "", StringComparison.Ordinal);
        var bytes = EncodedByte().Replace(body, match => ((char)Convert.ToByte(match.Groups[1].Value, 16)).ToString());
        return Encoding.UTF8.GetString(Encoding.Latin1.GetBytes(bytes));
    }

    [GeneratedRegex(@"#t=(\S+)")]
    private static partial Regex Link();

    [GeneratedRegex("=([0-9A-F]{2})")]
    private static partial Regex EncodedByte();
}