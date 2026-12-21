using System.Data.Common;

using Edvaniq.Services.Content.Application;
using Edvaniq.Services.Content.Domain;
using Edvaniq.Services.Content.Infrastructure;
using Edvaniq.Testing;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Edvaniq.Services.Content.IntegrationTests;

// each test seeds its own month far back, the rollup folds everything before its cutoff
public sealed class AiUsageRollupTests(ServiceFactory service) : IClassFixture<ServiceFactory>, IDisposable
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private readonly TestTime time = new();

    private readonly CommandFault fault = new();

    private WebApplicationFactory<Program>? host;

    private IServiceProvider Services => (host ??= service.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
    {
        services.AddSingleton<TimeProvider>(time);
        services.ConfigureDbContext<ContentDbContext>(options => options.AddInterceptors(fault));
    }))).Services;

    [Fact]
    public async Task OlderDays_GoIntoDailySums_AtMidnightUtc()
    {
        var today = OldDay();
        var user = NewUser();
        var due = today.AddDays(-AiUsageRollup.KeepDays - 1).ToDateTime(new TimeOnly(23, 59, 59), DateTimeKind.Utc);
        var kept = today.AddDays(-AiUsageRollup.KeepDays).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        await SeedAsync(Attempt(user, due, 0.5m), Attempt(user, kept, 2m));

        SetNow(today.AddDays(-1).ToDateTime(new TimeOnly(23, 59, 59), DateTimeKind.Utc));
        Assert.Equal(0, await Rollup().FoldAsync(Cancel));
        Assert.Equal([due, kept], await AttemptTimesAsync(user));

        SetNow(today.ToDateTime(new TimeOnly(0, 0, 1), DateTimeKind.Utc));
        Assert.Equal(1, await Rollup().FoldAsync(Cancel));

        Assert.Equal([kept], await AttemptTimesAsync(user));
        var sum = Assert.Single(await SumsAsync(DateOnly.FromDateTime(due), DateOnly.FromDateTime(due)));
        Assert.Equal((1, 1, 0.5m), (sum.Calls, sum.Attempts, sum.Cost));
    }

    [Fact]
    public async Task Totals_StayTheSame_AndLeadToNoUser()
    {
        var (from, to, users) = await SeedMonthAsync();
        var before = await PerDayAsync(from, to);
        var budgetBefore = await BudgetAsync();

        Assert.True(await Rollup().FoldAsync(Cancel) > 0);

        Assert.Equal(before, await PerDayAsync(from, to));
        Assert.Equal(budgetBefore, await BudgetAsync());
        Assert.Empty(await PerUserAsync(from, to));
        foreach (var user in users)
        {
            Assert.Empty(await AttemptTimesAsync(user));
        }

        Assert.Equal(0, await Rollup().FoldAsync(Cancel));
        Assert.Equal(before, await PerDayAsync(from, to));
    }

    [Fact]
    public async Task BrokenOff_ChangesNothing_AndTheNextRunFoldsOnce()
    {
        var (from, to, users) = await SeedMonthAsync();
        var before = await PerDayAsync(from, to);
        var attempts = await CountAttemptsAsync(users);

        fault.Armed = true;
        await Assert.ThrowsAnyAsync<Exception>(() => Rollup().FoldAsync(Cancel));
        fault.Armed = false;

        Assert.Equal(before, await PerDayAsync(from, to));
        Assert.Equal(attempts, await CountAttemptsAsync(users));
        Assert.Empty(await SumsAsync(from, to));

        await Rollup().FoldAsync(Cancel);

        Assert.Equal(before, await PerDayAsync(from, to));
        Assert.Equal(0, await CountAttemptsAsync(users));
    }

    [Fact]
    public async Task TwoAtOnce_CountEachAttemptOnce()
    {
        var (from, to, users) = await SeedMonthAsync();
        var before = await PerDayAsync(from, to);

        var runs = Enumerable.Range(0, 2).Select(_ => Task.Run(async () =>
        {
            try
            {
                await Rollup().FoldAsync(Cancel);
            }
            catch (DbUpdateException)
            {
                // deadlock or duplicate key, that save rolled back
            }
        }, Cancel));
        await Task.WhenAll(runs);
        await Rollup().FoldAsync(Cancel);

        Assert.Equal(before, await PerDayAsync(from, to));
        Assert.Equal(0, await CountAttemptsAsync(users));
    }

    public void Dispose() => host?.Dispose();

    // ten days early in a month from two users, now set to its 26th
    private async Task<(DateOnly From, DateOnly To, string[] Users)> SeedMonthAsync()
    {
        var today = OldDay();
        var first = new DateOnly(today.Year, today.Month, 1);
        string[] users = [NewUser(), NewUser()];
        var attempts = new List<AiAttempt>();
        for (var day = 0; day < 10; day++)
        {
            var at = first.AddDays(day).ToDateTime(new TimeOnly(day, 30), DateTimeKind.Utc);
            var call = Guid.NewGuid();
            attempts.Add(Attempt(users[day % 2], at, day % 3 == 0 ? null : 0.01m * day, purpose: AiAttempt.Topics, call: call));
            attempts.Add(Attempt(users[day % 2], at.AddMinutes(1), 0.02m, purpose: AiAttempt.Topics, call: call, attempt: 2));
            attempts.Add(Attempt(users[(day + 1) % 2], at, 0.003m, purpose: AiAttempt.Summary, model: "vendor/model-2"));
        }

        await SeedAsync([.. attempts]);
        SetNow(first.AddDays(25).ToDateTime(new TimeOnly(12, 0), DateTimeKind.Utc));
        return (first, first.AddDays(9), users);
    }

    // #560: no document behind it, still in the budget and the daily sums
    [Fact]
    public async Task OutlineCall_CountsInBudgetAndSums_ButForNoDocument()
    {
        var today = OldDay();
        var user = NewUser();
        var at = today.AddDays(-AiUsageRollup.KeepDays - 1).ToDateTime(new TimeOnly(12, 0), DateTimeKind.Utc);
        var day = DateOnly.FromDateTime(at);
        SetNow(at.AddHours(1));
        var spent = await BudgetAsync();

        await SeedAsync(AiAttempt.Of(
            Guid.NewGuid(), 1, user, Guid.Empty, AiAttempt.Outline, "vendor/model-1", "outline-1", at, TimeSpan.FromSeconds(1), 100, 20,
            0.75m, AiAttemptOutcome.Answered, AiReference.Outline(Guid.NewGuid())));

        Assert.Equal(spent + 0.75m, await BudgetAsync());
        Assert.Equal(0.75m, (await PerUserAsync(day, day))[user].Cost);
        Assert.Empty(await PerDocumentAsync(day, day));

        SetNow(today.ToDateTime(new TimeOnly(0, 0, 1), DateTimeKind.Utc));
        Assert.Equal(1, await Rollup().FoldAsync(Cancel));

        var sum = Assert.Single(await SumsAsync(day, day));
        Assert.Equal((AiAttempt.Outline, 1, 0.75m), (sum.Purpose, sum.Calls, sum.Cost));
        Assert.Empty(await AttemptTimesAsync(user));
    }

    private static int months;

    private static DateOnly OldDay() => new DateOnly(1950, 1, 21).AddMonths(Interlocked.Increment(ref months));

    private static string NewUser() => $"user-{Guid.NewGuid():N}";

    private static AiAttempt Attempt(
        string user, DateTime at, decimal? cost, string purpose = AiAttempt.Questions, string model = "vendor/model-1",
        Guid? call = null, int attempt = 1) =>
        AiAttempt.Of(
            call ?? Guid.NewGuid(), attempt, Document.Paste(user, Guid.NewGuid(), null, "Licht spaltet Wasser.", at), purpose, model,
            purpose + "-1", at, TimeSpan.FromMilliseconds(800), 100, 20, cost, AiAttemptOutcome.Answered);

    private void SetNow(DateTime now) => time.Advance(new DateTimeOffset(now) - time.GetUtcNow());

    private AiUsageRollup Rollup() =>
        ActivatorUtilities.CreateInstance<AiUsageRollup>(Services, NullLogger<AiUsageRollup>.Instance);

    private async Task SeedAsync(params AiAttempt[] attempts)
    {
        using var scope = Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ContentDbContext>();
        db.AiAttempts.AddRange(attempts);
        await db.SaveChangesAsync(Cancel);
    }

    private async Task<List<DateTime>> AttemptTimesAsync(string user)
    {
        using var scope = Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ContentDbContext>().AiAttempts.IgnoreQueryFilters()
            .Where(attempt => attempt.OwnerId == user).OrderBy(attempt => attempt.CalledAt).Select(attempt => attempt.CalledAt)
            .ToListAsync(Cancel);
    }

    private async Task<int> CountAttemptsAsync(string[] users)
    {
        using var scope = Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ContentDbContext>().AiAttempts.IgnoreQueryFilters()
            .CountAsync(attempt => users.Contains(attempt.OwnerId), Cancel);
    }

    private async Task<List<AiUsageDay>> SumsAsync(DateOnly from, DateOnly to)
    {
        var (start, end) = (from.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc), to.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));
        using var scope = Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ContentDbContext>().AiUsageDays.AsNoTracking()
            .Where(sum => sum.Day >= start && sum.Day < end).ToListAsync(Cancel);
    }

    private async Task<Dictionary<DateOnly, AiUsageTotal>> PerDayAsync(DateOnly from, DateOnly to)
    {
        using var scope = Services.CreateScope();
        return new(await scope.ServiceProvider.GetRequiredService<AiUsageReport>().PerDayAsync(from, to, Cancel));
    }

    private async Task<IReadOnlyDictionary<string, AiUsageTotal>> PerUserAsync(DateOnly from, DateOnly to)
    {
        using var scope = Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<AiUsageReport>().PerUserAsync(from, to, Cancel);
    }

    private async Task<IReadOnlyDictionary<Guid, AiUsageTotal>> PerDocumentAsync(DateOnly from, DateOnly to)
    {
        using var scope = Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<AiUsageReport>().PerDocumentAsync(from, to, Cancel);
    }

    private async Task<decimal> BudgetAsync()
    {
        using var scope = Services.CreateScope();
        return (await scope.ServiceProvider.GetRequiredService<IAiBudget>().StateAsync(Cancel)).Spent;
    }

    // fails the delete after the sums went out in the same transaction
    private sealed class CommandFault : DbCommandInterceptor
    {
        public volatile bool Armed;

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default) =>
            Fail(command) ? throw new InvalidOperationException("broken off") : base.ReaderExecutingAsync(command, eventData, result, cancellationToken);

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default) =>
            Fail(command) ? throw new InvalidOperationException("broken off") : base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);

        private bool Fail(DbCommand command) =>
            Armed && command.CommandText.Contains("DELETE", StringComparison.OrdinalIgnoreCase)
            && command.CommandText.Contains("AiAttempts", StringComparison.Ordinal);
    }
}