using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;

using Edvaniq.Services.Planning.Domain;
using Edvaniq.Services.Planning.Infrastructure;
using Edvaniq.Testing;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Edvaniq.Services.Planning.IntegrationTests;

// #541, #540: only Content and Knowledge hear which learning goals were deleted
public sealed class DeletedLearningGoalTests(ServiceFactory service) : IClassFixture<ServiceFactory>
{
    private const string Route = "/internal/deleted-learning-goals";

    // Of its own per test, the route answers for all users
    private static readonly DateTime Recent = Whole(DateTime.UtcNow.AddDays(-1));

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("content")]
    [InlineData("knowledge")]
    public async Task ContentAndKnowledge_GetTheDeletedGoalsOfAllUsers(string client)
    {
        var alice = DeletedLearningGoal.Of(NewUser("alice"), Guid.NewGuid(), Recent, deleteOwnCards: true);
        var bob = DeletedLearningGoal.Of(NewUser("bob"), Guid.NewGuid(), Recent.AddSeconds(1), deleteOwnCards: false);
        await AddAsync(bob, alice);

        var goals = await SinceAsync(client, Recent, alice, bob);

        Assert.All(goals, goal => Assert.Equal(["id", "userId", "deletedAt", "deleteOwnCards", "confirmed"], goal.EnumerateObject().Select(field => field.Name)));
        Assert.Equal(
            [(alice.LearningGoalId, alice.OwnerId, Recent, true), (bob.LearningGoalId, bob.OwnerId, Recent.AddSeconds(1), false)],
            goals.Select(goal => (
                goal.GetProperty("id").GetGuid(),
                goal.GetProperty("userId").GetString()!,
                goal.GetProperty("deletedAt").GetDateTime(),
                goal.GetProperty("deleteOwnCards").GetBoolean())));
        Assert.All(goals, goal => Assert.EndsWith("Z", goal.GetProperty("deletedAt").GetString(), StringComparison.Ordinal));
    }

    [Fact]
    public async Task Since_IncludesTheMomentItself_AndLeavesOutOlderConfirmedOnes()
    {
        var older = DeletedLearningGoal.Of(NewUser("alice"), Guid.NewGuid(), Recent.AddMicroseconds(-1));
        var exact = DeletedLearningGoal.Of(NewUser("alice"), Guid.NewGuid(), Recent);
        older.Confirm(GoalDataService.Content, Recent);
        exact.Confirm(GoalDataService.Content, Recent);
        await AddAsync(older, exact);

        var goals = await SinceAsync("content", Recent, older, exact);

        Assert.Equal([exact.LearningGoalId], goals.Select(goal => goal.GetProperty("id").GetGuid()));
    }

    // DeletedAt is older than the commit, a poll in between can't see the goal yet
    [Fact]
    public async Task GoalCommittedAfterAPoll_IsFoundByTheNextOne()
    {
        var late = DeletedLearningGoal.Of(NewUser("alice"), Guid.NewGuid(), Whole(DateTime.UtcNow));
        var polledAt = late.DeletedAt.AddSeconds(2);
        Assert.Empty(await SinceAsync("knowledge", late.DeletedAt.AddMinutes(-5), late));
        await AddAsync(late);

        Assert.Single(await SinceAsync("knowledge", polledAt, late));
    }

    // Missing from the list says nothing about a goal, so nobody may delete because of it
    [Fact]
    public async Task ExistingAndUnknownGoals_AreNotListed()
    {
        var alice = NewUser("alice");
        using var client = ClientWith(TestTokens.Create(alice));
        using var created = await client.PostAsJsonAsync("/learning-goals", new { kind = "FreeLearning", name = "Bio", level = "UpperSecondary", outputLanguage = "de" }, Cancel);
        var existing = (await created.Content.ReadFromJsonAsync<JsonElement>(Cancel)).GetProperty("id").GetGuid();

        Assert.Empty(await SinceAsync(
            "content",
            DateTime.UtcNow.AddDays(-30),
            DeletedLearningGoal.Of(alice, existing, Recent),
            DeletedLearningGoal.Of(alice, Guid.NewGuid(), Recent)));
    }

    [Fact]
    public async Task WithoutAChoice_TheOwnCardsStay()
    {
        var goal = DeletedLearningGoal.Of(NewUser("alice"), Guid.NewGuid(), Recent);
        await AddAsync(goal);

        Assert.False(Assert.Single(await SinceAsync("content", Recent, goal)).GetProperty("deleteOwnCards").GetBoolean());
    }

    // The same moment with an offset, and without a zone it counts as UTC.
    [Theory]
    [InlineData("2026-12-01T10:00:00Z")]
    [InlineData("2026-12-01T11:00:00%2B01:00")]
    [InlineData("2026-12-01T10:00:00")]
    public async Task Since_IsReadAsUtc(string since)
    {
        var at = new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc);
        var before = DeletedLearningGoal.Of(NewUser("alice"), Guid.NewGuid(), at.AddMinutes(-1));
        var after = DeletedLearningGoal.Of(NewUser("alice"), Guid.NewGuid(), at.AddMinutes(1));
        before.Confirm(GoalDataService.Content, at);
        after.Confirm(GoalDataService.Content, at);
        await AddAsync(before, after);

        var goals = await SinceAsync("content", since, before, after);

        Assert.Equal([after.LearningGoalId], goals.Select(goal => goal.GetProperty("id").GetGuid()));
    }

    [Theory]
    [InlineData("")]
    [InlineData("?since=gestern")]
    public async Task WithoutAValidSince_ItIsABadRequest(string query) =>
        Assert.Equal(HttpStatusCode.BadRequest, await StatusAsync(TestTokens.CreateForClient("content"), Route + query));

    // The gateway passes everything below /planning on, the endpoint has to refuse by itself
    [Fact]
    public async Task EveryoneElse_IsTurnedAway()
    {
        var path = $"{Route}?since=2026-12-01T10:00:00Z";
        string Internal(string subject, string client) =>
            TestTokens.Create(subject, audience: TestTokens.InternalAudience, claims: [new Claim("client_id", client)]);

        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(null, path));
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(TestTokens.Create(NewUser("alice")), path));
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(TestTokens.CreateForClient("web", TestTokens.Audience), path));
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(TestTokens.CreateForClient("content", TestTokens.Audience), path));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(TestTokens.CreateForClient("web"), path));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(TestTokens.Create("alice", audience: TestTokens.InternalAudience), path));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(Internal("alice", "content"), path));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(Internal("knowledge", "content"), path));
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(TestTokens.CreateForClient("knowledge"), path));
    }

    [Fact]
    public async Task Retention_ForgetsAGoal_ThirtyDaysAfterTheLastConfirmation()
    {
        var (past, within) = (Whole(DateTime.UtcNow.AddDays(-30).AddMinutes(-1)), Whole(DateTime.UtcNow.AddDays(-30).AddMinutes(5)));
        DeletedLearningGoal Deleted(DateTime? content, DateTime? knowledge)
        {
            var goal = DeletedLearningGoal.Of(NewUser("alice"), Guid.NewGuid(), past.AddDays(-1));
            if (content is { } first)
            {
                goal.Confirm(GoalDataService.Content, first);
            }

            if (knowledge is { } second)
            {
                goal.Confirm(GoalDataService.Knowledge, second);
            }

            return goal;
        }

        var done = Deleted(past, past);
        DeletedLearningGoal[] kept = [Deleted(past, within), Deleted(past, null), Deleted(null, past), Deleted(null, null)];
        await AddAsync([done, .. kept]);

        service.Services.GetServices<IHostedService>().OfType<DeletedLearningGoalRetention>().Single().RunOnce();

        using var scope = service.Services.CreateScope();
        var left = await scope.ServiceProvider.GetRequiredService<PlanningDbContext>().DeletedLearningGoals.IgnoreQueryFilters()
            .Select(goal => goal.LearningGoalId)
            .ToListAsync(Cancel);
        Assert.DoesNotContain(done.LearningGoalId, left);
        Assert.All(kept, goal => Assert.Contains(goal.LearningGoalId, left));
    }

    private static string NewUser(string name) => $"{name}-{Guid.NewGuid():N}";

    // The column keeps microseconds.
    private static DateTime Whole(DateTime value) => new(value.Ticks - (value.Ticks % 10), DateTimeKind.Utc);

    private async Task AddAsync(params DeletedLearningGoal[] goals)
    {
        using var scope = service.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PlanningDbContext>();
        db.DeletedLearningGoals.AddRange(goals);
        await db.SaveChangesAsync(Cancel);
    }

    private Task<List<JsonElement>> SinceAsync(string client, DateTime since, params DeletedLearningGoal[] mine) =>
        SinceAsync(client, since.ToString("O"), mine);

    // Only the test's own goals, in the order of the answer.
    private async Task<List<JsonElement>> SinceAsync(string client, string since, params DeletedLearningGoal[] mine)
    {
        using var caller = ClientWith(TestTokens.CreateForClient(client));
        var goals = await caller.GetFromJsonAsync<List<JsonElement>>($"{Route}?since={since}", Cancel);
        return [.. goals!.Where(goal => mine.Any(own => own.LearningGoalId == goal.GetProperty("id").GetGuid()))];
    }

    private async Task<HttpStatusCode> StatusAsync(string? token, string path)
    {
        using var client = ClientWith(token);
        using var response = await client.GetAsync(path, Cancel);
        return response.StatusCode;
    }

    private HttpClient ClientWith(string? token)
    {
        var client = service.CreateClient();
        client.DefaultRequestHeaders.Authorization = token is null ? null : new AuthenticationHeaderValue("Bearer", token);
        return client;
    }
}