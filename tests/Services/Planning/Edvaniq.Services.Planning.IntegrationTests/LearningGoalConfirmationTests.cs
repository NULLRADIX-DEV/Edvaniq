using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;

using Edvaniq.Services.Planning.Api;
using Edvaniq.Services.Planning.Application;
using Edvaniq.Services.Planning.Domain;
using Edvaniq.Services.Planning.Infrastructure;
using Edvaniq.Testing;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Edvaniq.Services.Planning.IntegrationTests;

// #1243: Content and Knowledge confirm a deleted learning goal, an open one stays visible
public sealed class LearningGoalConfirmationTests(ServiceFactory service) : IClassFixture<ServiceFactory>, IAsyncLifetime
{
    private static readonly DateTime LongAgo = new(2026, 1, 5, 10, 0, 0, DateTimeKind.Utc);

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    // The limit and the count of the alarm are about all goals
    public async ValueTask InitializeAsync()
    {
        using var scope = service.Services.CreateScope();
        await Markers(scope).ExecuteDeleteAsync(Cancel);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Theory]
    [InlineData("content", "knowledge")]
    [InlineData("knowledge", "content")]
    public async Task Confirmation_CountsForTheCallerOnly_AndTheFirstStays(string client, string other)
    {
        var goal = Goal(LongAgo);
        await AddAsync(goal);

        Assert.Equal(HttpStatusCode.NoContent, await ConfirmAsync(TestTokens.CreateForClient(client), goal.LearningGoalId));
        var first = Marker(goal);
        Assert.Equal(HttpStatusCode.NoContent, await ConfirmAsync(TestTokens.CreateForClient(client), goal.LearningGoalId));

        var (mine, theirs) = client == "content" ? (GoalDataService.Content, GoalDataService.Knowledge) : (GoalDataService.Knowledge, GoalDataService.Content);
        Assert.NotNull(first.ConfirmedAt(mine));
        Assert.Equal((first.ConfirmedAt(mine), null), (Marker(goal).ConfirmedAt(mine), Marker(goal).ConfirmedAt(theirs)));
        Assert.Empty(await ListedAsync(client, DateTime.UtcNow));
        Assert.Equal([(goal.LearningGoalId, true)], await ListedAsync(client, LongAgo));
        Assert.Equal([(goal.LearningGoalId, false)], await ListedAsync(other, DateTime.UtcNow));
    }

    [Fact]
    public async Task UnknownGoal_IsNotFound() =>
        Assert.Equal(HttpStatusCode.NotFound, await ConfirmAsync(TestTokens.CreateForClient("content"), Guid.NewGuid()));

    [Fact]
    public async Task EveryoneElse_IsTurnedAway_AndConfirmsNothing()
    {
        var goal = Goal(LongAgo);
        await AddAsync(goal);
        string Internal(string subject, string client) =>
            TestTokens.Create(subject, audience: TestTokens.InternalAudience, claims: [new Claim("client_id", client)]);

        Assert.Equal(HttpStatusCode.Unauthorized, await ConfirmAsync(null, goal.LearningGoalId));
        Assert.Equal(HttpStatusCode.Unauthorized, await ConfirmAsync(TestTokens.Create(goal.OwnerId), goal.LearningGoalId));
        Assert.Equal(HttpStatusCode.Unauthorized, await ConfirmAsync(TestTokens.CreateForClient("content", TestTokens.Audience), goal.LearningGoalId));
        Assert.Equal(HttpStatusCode.Forbidden, await ConfirmAsync(TestTokens.CreateForClient("web"), goal.LearningGoalId));
        Assert.Equal(HttpStatusCode.Forbidden, await ConfirmAsync(TestTokens.CreateForClient("identity"), goal.LearningGoalId));
        Assert.Equal(HttpStatusCode.Forbidden, await ConfirmAsync(Internal("knowledge", "content"), goal.LearningGoalId));

        Assert.Equal((null, null), (Marker(goal).ContentConfirmedAt, Marker(goal).KnowledgeConfirmedAt));
    }

    // Open goals come first, and a confirmed one makes room for the next
    [Fact]
    public async Task List_IsLimited_AndNoOpenGoalIsLost()
    {
        var open = Enumerable.Range(0, IDeletedLearningGoals.MaxListed + 1).Select(index => Goal(LongAgo.AddMinutes(index))).ToArray();
        var confirmed = Goal(LongAgo.AddDays(-1));
        confirmed.Confirm(GoalDataService.Content, LongAgo);
        await AddAsync([confirmed, .. open]);
        var ids = open.Select(goal => goal.LearningGoalId).ToList();

        Assert.Equal(ids[..^1], (await ListedAsync("content", confirmed.DeletedAt)).Select(goal => goal.Id));
        await ConfirmAsync(TestTokens.CreateForClient("content"), ids[0]);

        Assert.Equal(ids[1..], (await ListedAsync("content", confirmed.DeletedAt)).Select(goal => goal.Id));
    }

    [Fact]
    public async Task OpenLongerThanADay_RaisesTheAlarm()
    {
        var (overdue, half, done, young) = (Goal(DateTime.UtcNow.AddHours(-25)), Goal(DateTime.UtcNow.AddHours(-25)), Goal(DateTime.UtcNow.AddHours(-25)), Goal(DateTime.UtcNow.AddHours(-23)));
        half.Confirm(GoalDataService.Knowledge, DateTime.UtcNow);
        done.Confirm(GoalDataService.Content, DateTime.UtcNow);
        done.Confirm(GoalDataService.Knowledge, DateTime.UtcNow);
        await AddAsync(overdue, half, done, young);

        service.Services.GetServices<IHostedService>().OfType<DeletedLearningGoalRetention>().Single().RunOnce();

        Assert.Contains(service.Logs.Entries, entry => entry.Message == "Learning goal deletions not confirmed within 24 hours: 2");
    }

    // #546: a backup brings the goal back, its marker is new and nobody has confirmed it.
    [Fact]
    public async Task RepeatedDeletion_IsOpenForBothServices_UntilTheyConfirm()
    {
        var back = LearningGoal.CreateDefault($"alice-{Guid.NewGuid():N}", LongAgo.AddDays(-1));
        using (var scope = service.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PlanningDbContext>();
            db.LearningGoals.Add(back);
            await db.SaveChangesAsync(Cancel);
        }

        await DeletionLists.RepeatAsync(service.Services, DeletionLists.Of(("learning-goal", $"{back.Id}", LongAgo, true)));

        foreach (var client in new[] { "content", "knowledge" })
        {
            Assert.Equal([(back.Id, false)], await ListedAsync(client, DateTime.UtcNow));
            Assert.Equal(HttpStatusCode.NoContent, await ConfirmAsync(TestTokens.CreateForClient(client), back.Id));
            Assert.Equal([(back.Id, true)], await ListedAsync(client, LongAgo));
        }
    }

    [Fact]
    public async Task OwnerlessDeletion_IsNotListed_AndRaisesNoAlarm()
    {
        await DeletionLists.RepeatAsync(
            service.Services, DeletionLists.Of(("learning-goal", $"{Guid.NewGuid()}", DateTime.UtcNow.AddDays(-2), null)));
        var before = Alarms();

        service.Services.GetServices<IHostedService>().OfType<DeletedLearningGoalRetention>().Single().RunOnce();

        Assert.Equal(before, Alarms());
        Assert.Empty(await ListedAsync("content", LongAgo));
    }

    [Fact]
    public async Task Command_ShowsEachService_AndNothingOfTheUser()
    {
        Assert.Equal((DeletionCommand.Ok, "no deletions"), await CommandAsync());
        var goal = Goal(LongAgo);
        goal.Confirm(GoalDataService.Content, LongAgo.AddMinutes(3));
        await AddAsync(goal);

        var (exitCode, output) = await CommandAsync();

        Assert.Equal(DeletionCommand.Ok, exitCode);
        Assert.Equal(
            [$"{goal.LearningGoalId:D} deleted 2026-01-05 10:00Z", "  content confirmed 2026-01-05 10:03Z", "  knowledge open"],
            output.Split(Environment.NewLine));
        using var error = new StringWriter();
        Assert.Equal(DeletionCommand.Invalid, await DeletionCommand.RunAsync(service.Services, ["deletions", "drop"], TextWriter.Null, error));
        Assert.Equal("Usage: deletions list.", error.ToString().Trim());
    }

    private int Alarms() =>
        service.Logs.Entries.Count(entry => entry.Message.StartsWith("Learning goal deletions not confirmed", StringComparison.Ordinal));

    private static DeletedLearningGoal Goal(DateTime deletedAt) => DeletedLearningGoal.Of($"alice-{Guid.NewGuid():N}", Guid.NewGuid(), deletedAt);

    private static IQueryable<DeletedLearningGoal> Markers(IServiceScope scope) =>
        scope.ServiceProvider.GetRequiredService<PlanningDbContext>().DeletedLearningGoals.IgnoreQueryFilters();

    private DeletedLearningGoal Marker(DeletedLearningGoal goal)
    {
        using var scope = service.Services.CreateScope();
        return Markers(scope).AsNoTracking().Single(marker => marker.LearningGoalId == goal.LearningGoalId);
    }

    private async Task AddAsync(params DeletedLearningGoal[] goals)
    {
        using var scope = service.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PlanningDbContext>();
        db.DeletedLearningGoals.AddRange(goals);
        await db.SaveChangesAsync(Cancel);
    }

    private async Task<List<(Guid Id, bool Confirmed)>> ListedAsync(string client, DateTime since)
    {
        using var caller = ClientWith(TestTokens.CreateForClient(client));
        var goals = await caller.GetFromJsonAsync<List<JsonElement>>($"/internal/deleted-learning-goals?since={since:O}", Cancel);
        return [.. goals!.Select(goal => (goal.GetProperty("id").GetGuid(), goal.GetProperty("confirmed").GetBoolean()))];
    }

    private async Task<HttpStatusCode> ConfirmAsync(string? token, Guid goal)
    {
        using var client = ClientWith(token);
        using var response = await client.PutAsync($"/internal/deleted-learning-goals/{goal}/confirmation", null, Cancel);
        return response.StatusCode;
    }

    private async Task<(int ExitCode, string Output)> CommandAsync()
    {
        using var output = new StringWriter();
        var exitCode = await DeletionCommand.RunAsync(service.Services, ["deletions", "list"], output, TextWriter.Null);
        return (exitCode, output.ToString().TrimEnd());
    }

    private HttpClient ClientWith(string? token)
    {
        var client = service.CreateClient();
        client.DefaultRequestHeaders.Authorization = token is null ? null : new AuthenticationHeaderValue("Bearer", token);
        return client;
    }
}