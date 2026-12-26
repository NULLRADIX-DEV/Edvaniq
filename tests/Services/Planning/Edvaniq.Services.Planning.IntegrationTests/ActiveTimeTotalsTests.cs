using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;

using Edvaniq.Services.Planning.Application;
using Edvaniq.Services.Planning.Domain;
using Edvaniq.Services.Planning.Infrastructure;
using Edvaniq.SharedKernel;
using Edvaniq.Testing;

using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Services.Planning.IntegrationTests;

// #565: the active time of today and this week over all sessions of the user
public sealed class ActiveTimeTotalsTests(ActiveTimeTotalsTests.ClockedService service) : IClassFixture<ActiveTimeTotalsTests.ClockedService>
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    // the case of A52
    [Fact]
    public async Task OnWednesday_TwoSessionsToday_AndOneOnMonday()
    {
        var user = NewUser();
        var monday = Learned(user, "2026-11-16T10:00:00Z", 5);
        monday.Complete(Utc("2026-11-16T10:06:00Z"));
        var finished = Learned(user, "2026-11-18T10:00:00Z", 2);
        finished.Complete(Utc("2026-11-18T10:03:00Z"));
        var brokenOff = Learned(user, "2026-11-18T11:00:00Z", 3);
        brokenOff.Abort(Utc("2026-11-18T11:04:00Z"));
        Store(user, monday, finished, brokenOff);

        Assert.Equal(new Totals(420, 780), await TotalsAsync(user, "2026-11-18T12:00:00Z"));
    }

    [Fact]
    public async Task RunningSession_CountsUpToItsLastSignal()
    {
        var user = NewUser();
        Store(user, Learned(user, "2026-11-18T10:00:00Z", 3));

        Assert.Equal(new Totals(180, 180), await TotalsAsync(user, "2026-11-18T10:04:00Z"));
    }

    [Fact]
    public async Task WithoutSessions_BothAreZero_AndForeignOnesDoNotCount()
    {
        var alice = NewUser();
        Store(alice, Learned(alice, "2026-11-18T10:00:00Z", 3));

        Assert.Equal(new Totals(0, 0), await TotalsAsync(NewUser(), "2026-11-18T12:00:00Z"));
    }

    // Monday, on again on Tuesday, asked on Wednesday
    [Fact]
    public async Task SessionGoneOnTheNextDay_KeepsBothDaysInTheWeek()
    {
        var user = NewUser();
        var session = Learned(user, "2026-11-16T17:00:00Z", 10);
        Store(user, session);

        await PostAsync(user, $"/sessions/{session.Id}/activity", "2026-11-17T17:00:00Z", HttpStatusCode.NoContent);
        await PostAsync(user, $"/sessions/{session.Id}/activity", "2026-11-17T17:03:00Z", HttpStatusCode.NoContent);

        Assert.Equal(new Totals(180, 780), await TotalsAsync(user, "2026-11-17T18:00:00Z"));
        Assert.Equal(new Totals(0, 780), await TotalsAsync(user, "2026-11-18T18:00:00Z"));
    }

    [Theory]
    [InlineData("abort")]
    [InlineData("complete")]
    public async Task SessionOnlyEndedOnTheNextDay_AddsNothingToToday(string end)
    {
        var user = NewUser();
        var session = Learned(user, "2026-11-17T17:00:00Z", 10);
        Store(user, session);

        await PostAsync(user, $"/sessions/{session.Id}/{end}", "2026-11-18T06:00:00Z", HttpStatusCode.OK);

        Assert.Equal(new Totals(0, 600), await TotalsAsync(user, "2026-11-18T06:01:00Z"));
    }

    // a start ends a session whose topic is gone
    [Fact]
    public async Task SessionEndedBecauseItsTopicIsGone_AddsNothingToToday()
    {
        var user = NewUser();
        var session = Learned(user, "2026-11-17T17:00:00Z", 10);
        Store(user, session);

        await PostAsync(user, "/sessions", "2026-11-18T06:00:00Z", HttpStatusCode.NotFound, new { blockId = Guid.NewGuid() });

        Assert.Equal(SessionOutcome.Aborted, Db(db => db.Sessions.IgnoreQueryFilters().AsNoTracking().Single(entry => entry.Id == session.Id)).Outcome);
        Assert.Equal(new Totals(0, 600), await TotalsAsync(user, "2026-11-18T06:01:00Z"));
    }

    [Fact]
    public async Task DeletedLearningGoal_TakesItsTimeWithIt()
    {
        var user = NewUser();
        Store(user, Learned(user, "2026-11-18T10:00:00Z", 3));

        Db(db => db.LearningGoals.IgnoreQueryFilters().Where(goal => goal.OwnerId == user).ExecuteDelete());

        Assert.Equal(new Totals(0, 0), await TotalsAsync(user, "2026-11-18T12:00:00Z"));
    }

    private static string NewUser() => $"alice-{Guid.NewGuid():N}";

    private static DateTime Utc(string value) => DateTime.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal);

    // a signal every minute
    private static Session Learned(string user, string start, int minutes)
    {
        var goal = LearningGoal.DefaultIdFor(user);
        var day = StudyDay.Of(Utc(start));
        var block = DayBlocks.WithIds(user, goal, day, [new Block(Guid.NewGuid(), 15)])[0];
        var session = Session.Start(Guid.NewGuid(), user, goal, day, block, Utc(start));
        foreach (var minute in Enumerable.Range(1, minutes))
        {
            session.RecordActivity(Utc(start).AddMinutes(minute));
        }

        return session;
    }

    private void Store(string user, params Session[] sessions) => Db(db =>
    {
        db.LearningGoals.Add(LearningGoal.CreateDefault(user, Utc("2026-11-01T10:00:00Z")));
        db.Sessions.AddRange(sessions);
        return db.SaveChanges();
    });

    private T Db<T>(Func<PlanningDbContext, T> action)
    {
        using var scope = service.Services.CreateScope();
        return action(scope.ServiceProvider.GetRequiredService<PlanningDbContext>());
    }

    private HttpClient ClientAt(string user, string now)
    {
        service.Clock.Now = Utc(now);
        var client = service.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Create(user));
        return client;
    }

    private async Task PostAsync(string user, string path, string now, HttpStatusCode expected, object? body = null)
    {
        using var client = ClientAt(user, now);
        using var response = await client.PostAsJsonAsync(path, body ?? new { }, Cancel);
        Assert.Equal(expected, response.StatusCode);
    }

    private async Task<Totals> TotalsAsync(string user, string now)
    {
        using var client = ClientAt(user, now);
        return (await client.GetFromJsonAsync<Totals>("/active-time", Cancel))!;
    }

    // outbox and inbox keep the real time
    public sealed class ClockedService(MySqlTestServer mysql) : ServiceFactory(mysql)
    {
        public TestClock Clock { get; } = new();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureTestServices(services =>
            {
                services.AddScoped(provider => ActivatorUtilities.CreateInstance<ActiveTimes>(provider, (TimeProvider)Clock));
                services.AddScoped(provider => ActivatorUtilities.CreateInstance<SessionChanges>(provider, (TimeProvider)Clock));
            });
        }
    }

    public sealed class TestClock : TimeProvider
    {
        public DateTime Now { get; set; }

        public override DateTimeOffset GetUtcNow() => new(Now);
    }

    private sealed record Totals(int TodaySeconds, int WeekSeconds);
}