using System.Text.Json;

using Edvaniq.BuildingBlocks.Messaging;
using Edvaniq.Services.Identity.Application;
using Edvaniq.Services.Identity.Contracts;
using Edvaniq.Services.Identity.Domain;
using Edvaniq.Services.Identity.Infrastructure;
using Edvaniq.Services.Identity.Infrastructure.Mail;
using Edvaniq.Testing;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Services.Identity.IntegrationTests;

// #1280: accounts nobody lets in or uses are deleted, an unused one only after a mail
public sealed class UnusedAccountTests(IdentityDatabase database) : IClassFixture<IdentityDatabase>
{
    private const string Password = "a long enough password";
    private const string NoticeSubject = "Dein Edvaniq-Konto wird bald gelöscht";
    private const string RevokedSubject = "Dein Edvaniq-Konto ist gesperrt";
    private static readonly TimeSpan ElevenMonths = TimeSpan.FromDays(338);
    private static readonly TimeSpan TwoMonths = TimeSpan.FromDays(62);

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task WaitingForApproval_GoesAfter30Days_LikeADeletionByTheUser()
    {
        var time = new TestTime();
        await using var identity = Identity(time);
        var minor = await AddAsync(identity, time, birthYear: time.GetUtcNow().Year - 14);

        time.Advance(TimeSpan.FromDays(30));
        await SweepAsync(identity);
        await SendAsync(identity);
        Assert.NotNull(await FindAsync(identity, minor.Id));
        Assert.DoesNotContain(Sender(identity).Sent, mail => mail.To == minor.Email);

        time.Advance(TimeSpan.FromDays(1));
        await SweepAsync(identity);
        await SweepAsync(identity);

        Assert.Null(await FindAsync(identity, minor.Id));
        Assert.Equal(1, await EventsAsync(identity, minor.Id));
        var deletion = await QueryAsync(identity, db => db.DeletionOperations.SingleAsync(item => item.UserId == minor.Id.ToString("D"), Cancel));
        Assert.Equal(DeletionTrigger.Retention, deletion.Trigger);
        var lines = string.Join('\n', identity.Logs.Entries.Select(entry => entry.Text));
        Assert.Contains("accounts without approval or login are deleted", lines, StringComparison.Ordinal);
        Assert.DoesNotContain(minor.Email!, lines, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Unused_GetsOneMail_AndGoes30DaysLater()
    {
        var time = new TestTime();
        await using var identity = Identity(time);
        var user = await AddAsync(identity, time);
        time.Advance(ElevenMonths);

        await SweepAsync(identity);
        await SweepAsync(identity);
        await SendAsync(identity);
        await SweepAsync(identity);
        await SendAsync(identity);

        var mail = Assert.Single(NoticesTo(identity, user));
        var noticed = (await FindAsync(identity, user.Id))!;
        var from = AccountRetention.DeletedFrom(noticed, noticed.DeletionNoticeAt!.Value);
        Assert.Contains($"frühestens am {from:dd.MM.yyyy},", mail.Body, StringComparison.Ordinal);
        Assert.Contains(IdentityFactory.PublicBaseUrl + "login", mail.Body, StringComparison.Ordinal);

        time.Advance(TimeSpan.FromDays(29));
        await SweepAsync(identity);
        Assert.NotNull(await FindAsync(identity, user.Id));

        time.Advance(TimeSpan.FromDays(2));
        await SweepAsync(identity);
        Assert.Null(await FindAsync(identity, user.Id));
        Assert.Equal(1, await EventsAsync(identity, user.Id));
    }

    [Fact]
    public async Task LoginAfterTheMail_KeepsTheAccount_UntilANewMail()
    {
        var time = new TestTime();
        await using var identity = Identity(time);
        var user = await AddAsync(identity, time);
        time.Advance(ElevenMonths);
        await SweepAsync(identity);
        await SendAsync(identity);

        await LoginAsync(identity, user);
        time.Advance(TwoMonths);
        await SweepAsync(identity);
        var kept = (await FindAsync(identity, user.Id))!;
        Assert.Equal(AccountRetention.DayOf((time.GetUtcNow() - TwoMonths).UtcDateTime), kept.UnusedSince);

        time.Advance(ElevenMonths);
        await SweepAsync(identity);
        await SendAsync(identity);
        Assert.NotNull(await FindAsync(identity, user.Id));
        Assert.Equal(2, NoticesTo(identity, user).Count);
    }

    // A login before the mail goes out makes it pointless
    [Fact]
    public async Task LoginBeforeTheMail_SendsNone()
    {
        var time = new TestTime();
        await using var identity = Identity(time);
        var user = await AddAsync(identity, time);
        time.Advance(ElevenMonths);
        await SweepAsync(identity);

        await LoginAsync(identity, user);
        await SendAsync(identity);

        Assert.Empty(NoticesTo(identity, user));
        Assert.Null((await FindAsync(identity, user.Id))!.DeletionNoticeAt);
    }

    [Fact]
    public async Task MailThatNeverGoesOut_KeepsTheAccount_AndTellsNobodyMailsAreLate()
    {
        var time = new TestTime();
        await using var identity = Identity(time);
        var user = await AddAsync(identity, time);
        Sender(identity).Outage = true;
        time.Advance(ElevenMonths + TwoMonths);

        for (var day = 0; day < 40; day += 10)
        {
            await SweepAsync(identity);
            await SendAsync(identity);
            time.Advance(TimeSpan.FromDays(10));
            Assert.False(await DelayedAsync(identity));
            await SendAsync(identity);
        }

        await SweepAsync(identity);
        Assert.Null((await FindAsync(identity, user.Id))!.DeletionNoticeAt);
        var lines = string.Join('\n', identity.Logs.Entries.Select(entry => entry.Text));
        Assert.Contains("deletion notices could not be sent within", lines, StringComparison.Ordinal);
        Assert.DoesNotContain(user.Email!, lines, StringComparison.OrdinalIgnoreCase);

        Sender(identity).Outage = false;
        await SendAsync(identity);
        Assert.Single(NoticesTo(identity, user));
    }

    [Fact]
    public async Task RevokedApproval_SendsAMail_AndGoesOnItsDay()
    {
        var time = new TestTime();
        await using var identity = Identity(time);
        var minor = await AddAsync(identity, time, birthYear: time.GetUtcNow().Year - 14);
        await ApprovalAsync(identity, approvals => approvals.ApproveAsync(minor.Email!, Cancel));
        time.Advance(TwoMonths);

        await ApprovalAsync(identity, approvals => approvals.RevokeAsync(minor.Email!, Cancel));
        await SendAsync(identity);
        await SweepAsync(identity);
        await SendAsync(identity);

        var mail = Assert.Single(Sender(identity).Sent, mail => mail.To == minor.Email);
        var goesOn = AccountRetention.DayOf(time.GetUtcNow().UtcDateTime.AddDays(31));
        Assert.Equal(RevokedSubject, mail.Subject);
        Assert.Contains($"Am {goesOn:dd.MM.yyyy} löschen wir", mail.Body, StringComparison.Ordinal);

        time.Advance(TimeSpan.FromDays(30));
        await SweepAsync(identity);
        Assert.NotNull(await FindAsync(identity, minor.Id));
        time.Advance(TimeSpan.FromDays(1));
        await SweepAsync(identity);
        Assert.Null(await FindAsync(identity, minor.Id));
        Assert.Equal(1, await EventsAsync(identity, minor.Id));
    }

    [Fact]
    public async Task ApprovedAgain_DropsTheWaitingMail_AndKeepsTheAccount()
    {
        var time = new TestTime();
        await using var identity = Identity(time);
        var minor = await AddAsync(identity, time, birthYear: time.GetUtcNow().Year - 14);
        await ApprovalAsync(identity, approvals => approvals.ApproveAsync(minor.Email!, Cancel));
        await ApprovalAsync(identity, approvals => approvals.RevokeAsync(minor.Email!, Cancel));
        await ApprovalAsync(identity, approvals => approvals.ApproveAsync(minor.Email!, Cancel));

        await SendAsync(identity);
        time.Advance(TwoMonths);
        await SweepAsync(identity);

        Assert.DoesNotContain(Sender(identity).Sent, mail => mail.To == minor.Email);
        Assert.Equal(AccountStatus.Active, (await FindAsync(identity, minor.Id))!.Status);
    }

    // #1278: active for two years, then the year of birth turns out wrong
    [Fact]
    public async Task CorrectedToAMinor_SendsAMail_AndGoesOnItsDay()
    {
        var time = new TestTime();
        await using var identity = Identity(time);
        var user = await AddAsync(identity, time);
        time.Advance(TimeSpan.FromDays(300));

        using (var scope = identity.Services.CreateScope())
        {
            var result = await scope.ServiceProvider.GetRequiredService<AccountCorrection>()
                .CorrectBirthYearAsync(user.Email, time.GetUtcNow().Year - 14, Cancel);
            Assert.Equal(CorrectionOutcome.AwaitsApproval, result.Outcome);
        }

        await SweepAsync(identity);
        Assert.NotNull(await FindAsync(identity, user.Id));
        await SendAsync(identity);
        await SweepAsync(identity);
        await SendAsync(identity);

        Assert.Equal(RevokedSubject, Assert.Single(Sender(identity).Sent, mail => mail.To == user.Email).Subject);
        time.Advance(TimeSpan.FromDays(30));
        await SweepAsync(identity);
        Assert.NotNull(await FindAsync(identity, user.Id));
        time.Advance(TimeSpan.FromDays(1));
        await SweepAsync(identity);
        Assert.Null(await FindAsync(identity, user.Id));
    }

    // #1279: shut before the mail goes out, kept for as long as it is shut
    [Fact]
    public async Task SuspendedAccount_GetsNoMail_AndStays_UntilItIsOpenAndUnusedAgain()
    {
        var time = new TestTime();
        await using var identity = Identity(time);
        var user = await AddAsync(identity, time);
        time.Advance(ElevenMonths);
        await SweepAsync(identity);
        await SuspensionAsync(identity, suspensions => suspensions.SuspendAsync(user.Email, Cancel));

        await SendAsync(identity);
        time.Advance(ElevenMonths + TwoMonths);
        await SweepAsync(identity);
        await SendAsync(identity);
        Assert.NotNull(await FindAsync(identity, user.Id));
        Assert.Empty(NoticesTo(identity, user));

        await SuspensionAsync(identity, suspensions => suspensions.UnsuspendAsync(user.Email, false, Cancel));
        await SweepAsync(identity);
        await SendAsync(identity);
        Assert.Empty(NoticesTo(identity, user));

        time.Advance(ElevenMonths);
        await SweepAsync(identity);
        await SendAsync(identity);
        Assert.Single(NoticesTo(identity, user));
    }

    // The user deletes the account between reading and saving
    [Fact]
    public async Task NoticeForAVanishedAccount_CostsNobodyElseTheirs()
    {
        var time = new TestTime();
        await using var identity = Identity(time);
        var gone = NewUser(time, 1990, "hash");
        var user = await AddAsync(identity, time);
        time.Advance(ElevenMonths);
        var sweep = identity.Services.GetRequiredService<AccountSweep>();

        Assert.False(sweep.QueueNotice(gone, MailKind.DeletionNotice));
        await SweepAsync(identity);
        await SendAsync(identity);

        Assert.Single(NoticesTo(identity, user));
    }

    // One account goes for its dead address, the other hears of its deletion in the same round
    [Fact]
    public async Task RoundThatDeletes_StillQueuesTheOtherNotices()
    {
        var time = new TestTime();
        await using var identity = Identity(time);
        var dead = await AddAsync(identity, time);
        time.Advance(TimeSpan.FromDays(150));
        var user = await AddAsync(identity, time);
        time.Advance(TimeSpan.FromDays(338));
        var today = AccountRetention.DayOf(time.GetUtcNow().UtcDateTime);
        await QueryAsync(identity, db => db.Accounts.Where(item => item.Id == dead.Id).ExecuteUpdateAsync(
            update => update
                .SetProperty(item => item.NoticeRefusedSince, today.AddDays(-40))
                .SetProperty(item => item.NoticeRefusedOn, today)
                .SetProperty(item => item.NoticeRefusals, AccountRetention.RefusedMails),
            Cancel));

        var (deleted, noticed) = await SweepAsync(identity);
        await SendAsync(identity);

        Assert.True(deleted >= 1 && noticed >= 1);
        Assert.Null(await FindAsync(identity, dead.Id));
        Assert.Single(NoticesTo(identity, user));
    }

    // Without another mail that gets through, the mail service itself may be the problem
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RefusedAddress_GoesAfter15Months_OnlyWhileOtherMailsGetThrough(bool othersGetThrough)
    {
        var time = new TestTime();
        await using var identity = Identity(time);
        // Accounts of other tests would get mails too
        await QueryAsync(identity, db => db.Accounts.ExecuteDeleteAsync(Cancel));
        var user = await AddAsync(identity, time);
        Sender(identity).Refuses = user.Email;
        time.Advance(ElevenMonths);

        foreach (var pause in new[] { 20, 20, 60, 25 })
        {
            if (othersGetThrough)
            {
                await QueueOtherAsync(identity, time);
                await SendAsync(identity);
            }

            await SweepAsync(identity);
            await SendAsync(identity);
            await SweepAsync(identity);
            Assert.NotNull(await FindAsync(identity, user.Id));
            time.Advance(TimeSpan.FromDays(pause));
        }

        if (othersGetThrough)
        {
            await QueueOtherAsync(identity, time);
            await SendAsync(identity);
        }

        await SweepAsync(identity);
        await SendAsync(identity);
        await SweepAsync(identity);

        Assert.Equal(othersGetThrough, await FindAsync(identity, user.Id) is null);
        Assert.Equal(othersGetThrough ? 1 : 0, await EventsAsync(identity, user.Id));
    }

    // The login has written its day but not committed when the sweep wants the account
    [Fact]
    public async Task LoginDuringTheDeletion_Wins()
    {
        var time = new TestTime();
        await using var identity = Identity(time);
        var user = await AddAsync(identity, time);
        time.Advance(ElevenMonths);
        await SweepAsync(identity);
        await SendAsync(identity);
        time.Advance(TwoMonths);
        Assert.True(AccountRetention.DeletionDue((await FindAsync(identity, user.Id))!, time.GetUtcNow().UtcDateTime));

        Task<bool> deletion;
        using (var login = identity.Services.CreateScope())
        {
            await using var transaction = await login.ServiceProvider.GetRequiredService<IIdentityTransactions>().BeginAsync(Cancel);
            Assert.True(await login.ServiceProvider.GetRequiredService<IAccounts>()
                .MarkUsedAsync(user.Id, AccountRetention.DayOf(time.GetUtcNow().UtcDateTime), Cancel));
            var sweep = identity.Services.GetRequiredService<AccountSweep>();
            deletion = Task.Run(() => sweep.DeleteIfStillDueAsync(user.Id, Cancel), Cancel);
            await Task.WhenAny(deletion, Task.Delay(TimeSpan.FromSeconds(1), Cancel));
            Assert.False(deletion.IsCompleted);
            await transaction.CommitAsync(Cancel);
        }

        Assert.False(await deletion);
        Assert.NotNull(await FindAsync(identity, user.Id));
        Assert.Equal(0, await EventsAsync(identity, user.Id));
    }

    // Accounts from before #1280 have no day yet, a team account never gets one
    [Fact]
    public async Task OlderAccounts_StartWithTheFirstRound_TeamAccountsNever()
    {
        var time = new TestTime();
        await using var identity = Identity(time);
        var old = await AddAsync(identity, time);
        var name = $"team-{Guid.NewGuid():N}"[..20];
        await identity.SetAccountAsync(name, Password);
        await QueryAsync(identity, db => db.Accounts.Where(item => item.Id == old.Id)
            .ExecuteUpdateAsync(update => update.SetProperty(item => item.UnusedSince, (DateOnly?)null), Cancel));
        time.Advance(ElevenMonths + TwoMonths);

        await SweepAsync(identity);
        using (var login = await identity.LoginAsync(name, Password))
        {
            login.EnsureSuccessStatusCode();
        }

        Assert.Equal(AccountRetention.DayOf(time.GetUtcNow().UtcDateTime), (await FindAsync(identity, old.Id))!.UnusedSince);
        var team = await QueryAsync(identity, db => db.Accounts.AsNoTracking().SingleAsync(item => item.Name == name, Cancel));
        Assert.Null(team.UnusedSince);
    }

    [Fact]
    public async Task OneRound_DeletesOnlySoMany()
    {
        var time = new TestTime();
        await using var identity = Identity(time);
        var year = time.GetUtcNow().Year - 14;
        await QueryAsync(identity, db =>
        {
            db.Accounts.AddRange(Enumerable.Range(0, AccountSweep.UnusedPerRound + 1).Select(_ => NewUser(time, year, "hash")));
            return db.SaveChangesAsync(Cancel);
        });
        time.Advance(TimeSpan.FromDays(31));

        var first = await SweepAsync(identity);
        var second = await SweepAsync(identity);

        Assert.Equal(AccountSweep.UnusedPerRound, first.Deleted);
        Assert.InRange(second.Deleted, 1, AccountSweep.UnusedPerRound);
    }

    private IdentityFactory Identity(TestTime time) => new(connectionString: database.ConnectionString, time: time);

    private static Account NewUser(TestTime time, int birthYear, string passwordHash)
    {
        var now = time.GetUtcNow().UtcDateTime;
        var account = Account.CreateUser($"lena-{Guid.NewGuid():N}@example.org", "Lernfuchs", birthYear, passwordHash, now);
        account.Confirm(now);
        return account;
    }

    private static async Task<Account> AddAsync(IdentityFactory identity, TestTime time, int birthYear = 1990)
    {
        var account = NewUser(time, birthYear, PasswordHasher.Hash(Password));
        await QueryAsync(identity, db =>
        {
            db.Accounts.Add(account);
            return db.SaveChangesAsync(Cancel);
        });
        return account;
    }

    private static async Task LoginAsync(IdentityFactory identity, Account user)
    {
        using var login = await identity.LoginAsync(user.Email!, Password);
        login.EnsureSuccessStatusCode();
    }

    private static async Task ApprovalAsync(IdentityFactory identity, Func<Approvals, Task<Account?>> change)
    {
        using var scope = identity.Services.CreateScope();
        Assert.NotNull(await change(scope.ServiceProvider.GetRequiredService<Approvals>()));
    }

    private static async Task SuspensionAsync(IdentityFactory identity, Func<Suspensions, Task<SuspensionResult?>> change)
    {
        using var scope = identity.Services.CreateScope();
        Assert.Equal(SuspensionOutcome.Changed, (await change(scope.ServiceProvider.GetRequiredService<Suspensions>()))!.Outcome);
    }

    private static async Task QueueOtherAsync(IdentityFactory identity, TestTime time)
    {
        var now = time.GetUtcNow().UtcDateTime;
        await QueryAsync(identity, db =>
        {
            var other = Account.CreateUser($"tom-{Guid.NewGuid():N}@example.org", "Lernfuchs", 1990, "hash", now);
            db.Accounts.Add(other);
            db.OutgoingMails.Add(OutgoingMail.For(other, MailKind.Confirmation, now));
            return db.SaveChangesAsync(Cancel);
        });
    }

    private static Task<(int Deleted, int Noticed)> SweepAsync(IdentityFactory identity) =>
        identity.Services.GetRequiredService<AccountSweep>().SweepUnusedAsync(Cancel);

    // More than one round, other tests of the class leave mails too
    private static async Task SendAsync(IdentityFactory identity)
    {
        var dispatcher = identity.Services.GetRequiredService<MailDispatcher>();
        while (await dispatcher.SendDueAsync(Cancel) > 0)
        {
        }
    }

    private static RecordingMailSender Sender(IdentityFactory identity) => identity.Services.GetRequiredService<RecordingMailSender>();

    private static List<MailMessage> NoticesTo(IdentityFactory identity, Account user) =>
        [.. Sender(identity).Sent.Where(mail => mail.To == user.Email && mail.Subject == NoticeSubject)];

    private static async Task<bool> DelayedAsync(IdentityFactory identity)
    {
        using var scope = identity.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<SystemMails>().DelayedAsync(Cancel);
    }

    private static Task<Account?> FindAsync(IdentityFactory identity, Guid id) =>
        QueryAsync(identity, db => db.Accounts.AsNoTracking().SingleOrDefaultAsync(account => account.Id == id, Cancel));

    private static async Task<int> EventsAsync(IdentityFactory identity, Guid id)
    {
        var subject = EventRoute.For(typeof(UserDeleted)).Subject;
        var payloads = await QueryAsync(identity, db => db.Set<OutboxMessage>()
            .Where(message => message.Subject == subject)
            .Select(message => message.Payload)
            .ToListAsync(Cancel));
        return payloads.Count(payload => JsonSerializer.Deserialize<UserDeleted>(payload, JsonSerializerOptions.Web)!.UserId == id.ToString("D"));
    }

    private static async Task<T> QueryAsync<T>(IdentityFactory identity, Func<IdentityDbContext, Task<T>> query)
    {
        using var scope = identity.Services.CreateScope();
        return await query(scope.ServiceProvider.GetRequiredService<IdentityDbContext>());
    }
}