using System.Net.Http.Headers;
using System.Net.Http.Json;

using Edvaniq.BuildingBlocks.Messaging;
using Edvaniq.Services.Planning.Application;
using Edvaniq.Services.Planning.Domain;
using Edvaniq.Services.Planning.Infrastructure;
using Edvaniq.Testing;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Edvaniq.Services.Planning.IntegrationTests;

// #546: a restore brings deleted data back, the list takes it out again.
public sealed class DeletionReplayTests(ServiceFactory service) : IClassFixture<ServiceFactory>
{
    private static readonly DateTime DeletedAt = new(DateTime.UtcNow.Date.AddDays(-1).Ticks, DateTimeKind.Utc);

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task DeletedThings_GoAgain_OthersStay_AndASecondRunFindsNothing()
    {
        var (alice, client) = NewUser("alice");
        var (erin, erinClient) = NewUser("erin");
        var (bob, bobClient) = NewUser("bob");
        var (deleted, kept) = (await CreateAsync(client, "Mathe"), await CreateAsync(client, "Bio"));
        await CreateAsync(erinClient, "Mathe");
        await CreateAsync(bobClient, "Mathe");
        AddTopic(alice, deleted);
        AddTopic(alice, kept);
        var ofBob = Rows(bob);
        var list = DeletionLists.Of(
            ("user", DeletedUser.HashOf(erin), DeletedAt, null),
            ("learning-goal", $"{deleted}", DeletedAt, true),
            ("document", $"{Guid.NewGuid()}", DeletedAt, null),
            ("topic", $"{Guid.NewGuid()}", DeletedAt, false));

        var planned = await DeletionLists.RepeatAsync(service.Services, list, dryRun: true);

        Assert.Equal(2, GoalsOf(alice).Count);
        var done = await DeletionLists.RepeatAsync(service.Services, list);
        Assert.Equal(planned.Select(line => line.Replace("to delete", "deleted")), done);
        Assert.Equal(
            ["learning-goal: 1 listed, 1 deleted, 0 without a choice", "user: 1 listed, 1 deleted, 0 without a choice"],
            done.Order(StringComparer.Ordinal));
        Assert.Equal([kept], GoalsOf(alice));
        Assert.Equal([kept], Query(db => db.KnownTopics.IgnoreQueryFilters().Where(topic => topic.OwnerId == alice).Select(topic => topic.LearningGoalId).ToList()));
        Assert.Empty(GoalsOf(erin));
        Assert.Equal(ofBob, Rows(bob));
        Assert.Contains($"\"key\":\"{deleted}\"", await DeletionLists.ExportAsync(service.Services));

        Assert.All(await DeletionLists.RepeatAsync(service.Services, list), line => Assert.Contains(" 0 deleted", line));
        Assert.Equal(ofBob, Rows(bob));
    }

    // Only Planning is as old as the backup, the other services still know the ids as deleted.
    [Fact]
    public async Task GoalsYoungerThanTheBackup_NeverGiveTheirIdAway()
    {
        var (alice, client) = NewUser("alice");
        var (first, second) = (LearningGoal.DefaultIdFor(alice), LearningGoal.DefaultIdFor(alice, 1));
        var list = DeletionLists.Of(("learning-goal", $"{first}", DeletedAt, true), ("learning-goal", $"{second}", DeletedAt.AddHours(1), null));
        await DeletionLists.RepeatAsync(service.Services, list);
        await DeletionLists.RepeatAsync(service.Services, list);
        Assert.True(await IsDeletedAsync(alice, first));
        Assert.Empty(MarkersOf(alice));

        var ids = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => DefaultAsync(client)));

        Assert.All(ids, id => Assert.Equal(LearningGoal.DefaultIdFor(alice, 2), id));
        Assert.Equal(LearningGoal.DefaultIdFor(alice, 2), await CreateAsync(client, "Bio"));
        Assert.Equal([(first, DeletedAt, true), (second, DeletedAt.AddHours(1), false)], MarkersOf(alice));
    }

    [Fact]
    public async Task OwnerlessDeletions_AreForgottenAfterThirtyDays_AndTheIdStaysGone()
    {
        var (alice, client) = NewUser("alice");
        var (used, unused) = (LearningGoal.DefaultIdFor(alice), Guid.NewGuid());
        var old = DateTime.UtcNow.AddDays(-31);
        await DeletionLists.RepeatAsync(
            service.Services, DeletionLists.Of(("learning-goal", $"{used}", old, null), ("learning-goal", $"{unused}", old, null)));
        await DefaultAsync(client);

        service.Services.GetServices<IHostedService>().OfType<DeletedLearningGoalRetention>().Single().RunOnce();

        Assert.False(Query(db => db.OwnerlessGoalDeletions.Any(goal => goal.LearningGoalId == used || goal.LearningGoalId == unused)));
        Assert.Equal(LearningGoal.DefaultIdFor(alice, 1), await DefaultAsync(client));
    }

    private (string User, HttpClient Client) NewUser(string name)
    {
        var user = $"{name}-{Guid.NewGuid():N}";
        var client = service.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Create(user));
        return (user, client);
    }

    private static async Task<Guid> CreateAsync(HttpClient client, string name)
    {
        using var response = await client.PostAsJsonAsync("/learning-goals", new { kind = "FreeLearning", name }, Cancel);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<Goal>(Cancel))!.Id;
    }

    private static async Task<Guid> DefaultAsync(HttpClient client)
    {
        using var response = await client.PostAsync("/learning-goals/default", null, Cancel);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<Goal>(Cancel))!.Id;
    }

    private void AddTopic(string user, Guid goal)
    {
        using var scope = service.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PlanningDbContext>();
        db.KnownTopics.Add(KnownTopic.Create(user, Guid.NewGuid(), goal, hidden: false));
        db.SaveChanges();
    }

    private async Task<bool> IsDeletedAsync(string user, Guid goal)
    {
        using var scope = service.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<IDeletedLearningGoals>().IsDeletedAsync(user, goal, Cancel);
    }

    private List<Guid> GoalsOf(string user) =>
        Query(db => db.LearningGoals.IgnoreQueryFilters().Where(goal => goal.OwnerId == user).Select(goal => goal.Id).ToList());

    private List<(Guid, DateTime, bool)> MarkersOf(string user) =>
        Query(db => db.DeletedLearningGoals.IgnoreQueryFilters().AsNoTracking().Where(goal => goal.OwnerId == user).OrderBy(goal => goal.DeletedAt)
            .AsEnumerable().Select(goal => (goal.LearningGoalId, goal.DeletedAt, goal.DeleteOwnCards)).ToList());

    private IReadOnlyDictionary<string, int> Rows(string user) => Query(db => OwnedRows.Of(db, user));

    private T Query<T>(Func<PlanningDbContext, T> query)
    {
        using var scope = service.Services.CreateScope();
        return query(scope.ServiceProvider.GetRequiredService<PlanningDbContext>());
    }

    private sealed record Goal(Guid Id);
}