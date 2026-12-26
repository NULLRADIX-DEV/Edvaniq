using System.Data.Common;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;

using Edvaniq.Services.Planning.Domain;
using Edvaniq.Services.Planning.Infrastructure;
using Edvaniq.Testing;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

using MySql.Data.MySqlClient;

namespace Edvaniq.Services.Planning.IntegrationTests;

// MySQL ends one of two saves that wait for each other, the request has to go on anyway
public sealed class LearningGoalDeadlockTests(ServiceFactory service) : IClassFixture<ServiceFactory>
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private readonly string alice = $"alice-{Guid.NewGuid():N}";

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TwoInsertsOfTheDefaultGoal_InADeadlock_BothSucceed(bool named)
    {
        using var scope = service.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PlanningDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync(Cancel);

        // Both wait for the same uncommitted row, its rollback gives both a lock the other one needs
        var deadlocks = new Deadlocks();
        var bothReady = new TaskCompletionSource();
        var ready = 0;
        await using var host = HostWith(deadlocks, async _ =>
        {
            if (Interlocked.Increment(ref ready) == 2)
            {
                db.LearningGoals.Add(LearningGoal.CreateDefault(alice, DateTime.UtcNow));
                await db.SaveChangesAsync(Cancel);
                bothReady.SetResult();
            }

            if (ready <= 2)
            {
                await bothReady.Task.WaitAsync(Timeout, Cancel);
            }
        });

        var requests = Task.WhenAll(PostAsync(host, named, "Mathe"), PostAsync(host, named, "Bio"));
        await bothReady.Task.WaitAsync(Timeout, Cancel);
        await WaitForAsync("INSERT INTO `LearningGoals`%", 2);
        await transaction.RollbackAsync(Cancel);
        var ids = await requests;

        Assert.Equal(1, deadlocks.Count);
        Assert.Contains(LearningGoal.DefaultIdFor(alice), ids);
        Assert.Equal(named ? 2 : 1, ids.Distinct().Count());
        Assert.Equal(ids.Distinct().Order(), StoredIds().Order());
    }

    [Fact]
    public async Task AnotherGoal_InADeadlock_IsStoredOnce()
    {
        var first = await PostAsync(service, named: true, "Mathe");
        using var scope = service.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PlanningDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync(Cancel);

        await GrowAsync(db);
        var saving = new TaskCompletionSource<Guid>();
        var deadlocks = new Deadlocks();
        await using var host = HostWith(deadlocks, async goal =>
        {
            if (!saving.Task.IsCompleted)
            {
                await db.LearningGoals.IgnoreQueryFilters().Where(item => item.OwnerId == alice).ExecuteUpdateAsync(
                    item => item.SetProperty(stored => stored.Goal, "Eine 2"), Cancel);
                saving.SetResult(goal);
            }
        });

        var request = PostAsync(host, named: true, "Bio");
        var id = await saving.Task.WaitAsync(Timeout, Cancel);
        await WaitForAsync("INSERT INTO `LearningGoals`%", 1);
        await db.LearningGoals.IgnoreQueryFilters().Where(item => item.Id == id).ExecuteUpdateAsync(
            item => item.SetProperty(stored => stored.Goal, "Eine 2"), Cancel);
        await transaction.RollbackAsync(Cancel);

        Assert.Equal(id, await request);
        Assert.Equal(1, deadlocks.Count);
        Assert.Equal(new[] { first, id }.Order(), StoredIds().Order());
    }

    [Fact]
    public async Task Deletion_InADeadlock_StartsOver()
    {
        var goal = await PostAsync(service, named: true, "Mathe");
        using var scope = service.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PlanningDbContext>();
        db.KnownTopics.Add(KnownTopic.Create(alice, Guid.NewGuid(), goal, hidden: false));
        await db.SaveChangesAsync(Cancel);
        await using var transaction = await db.Database.BeginTransactionAsync(Cancel);
        await GrowAsync(db);
        await db.KnownTopics.IgnoreQueryFilters().Where(topic => topic.LearningGoalId == goal).ExecuteUpdateAsync(
            topic => topic.SetProperty(stored => stored.Hidden, true), Cancel);

        var deadlocks = new Deadlocks();
        await using var host = HostWith(deadlocks, _ => Task.CompletedTask);
        using var client = ClientOf(host);
        var request = client.DeleteAsync($"/learning-goals/{goal}", Cancel);
        await WaitForAsync("DELETE%`KnownTopics`%", 1);
        await db.LearningGoals.IgnoreQueryFilters().Where(item => item.Id == goal).ExecuteUpdateAsync(
            item => item.SetProperty(stored => stored.Goal, "Eine 2"), Cancel);
        await transaction.RollbackAsync(Cancel);

        using var response = await request;
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Empty(StoredIds());
        Assert.Equal(1, deadlocks.Count);
    }

    // MySQL ends the smaller transaction, that has to be the one of the request
    private static async Task GrowAsync(PlanningDbContext db)
    {
        db.LearningGoals.AddRange(Enumerable.Range(0, 20).Select(_ => LearningGoal.CreateDefault($"bob-{Guid.NewGuid():N}", DateTime.UtcNow)));
        await db.SaveChangesAsync(Cancel);
    }

    private WebApplicationFactory<Program> HostWith(Deadlocks deadlocks, Func<Guid, Task> beforeInsert) =>
        service.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.ConfigureDbContext<PlanningDbContext>(options => options.AddInterceptors(deadlocks, new BeforeInsert(beforeInsert)))));

    private async Task<Guid> PostAsync(WebApplicationFactory<Program> host, bool named, string name)
    {
        using var client = ClientOf(host);
        using var response = named
            ? await client.PostAsJsonAsync("/learning-goals", new { kind = "FreeLearning", name }, Cancel)
            : await client.PostAsync("/learning-goals/default", null, Cancel);
        Assert.Equal(named ? HttpStatusCode.Created : HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<Goal>(Cancel))!.Id;
    }

    private HttpClient ClientOf(WebApplicationFactory<Program> host)
    {
        var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Create(alice));
        return client;
    }

    // The test user may not read the lock tables, but it sees its own statements
    private async Task WaitForAsync(string statement, int count)
    {
        using var scope = service.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PlanningDbContext>();
        var deadline = DateTime.UtcNow + Timeout;
        while (await db.Database.SqlQuery<int>(
            $"SELECT COUNT(*) AS Value FROM information_schema.PROCESSLIST WHERE INFO LIKE {statement} AND TIME >= 1").SingleAsync(Cancel) < count)
        {
            Assert.True(DateTime.UtcNow < deadline, "Nothing waited for a lock.");
            await Task.Delay(50, Cancel);
        }
    }

    private List<Guid> StoredIds()
    {
        using var scope = service.Services.CreateScope();
        return [.. scope.ServiceProvider.GetRequiredService<PlanningDbContext>().LearningGoals.IgnoreQueryFilters()
            .Where(goal => goal.OwnerId == alice).Select(goal => goal.Id)];
    }

    private sealed record Goal(Guid Id);

    private sealed class BeforeInsert(Func<Guid, Task> other) : SaveChangesInterceptor
    {
        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (eventData.Context!.ChangeTracker.Entries<LearningGoal>().SingleOrDefault(entry => entry.State == EntityState.Added) is { } entry)
            {
                await other(entry.Entity.Id);
            }

            return result;
        }
    }

    private sealed class Deadlocks : DbCommandInterceptor
    {
        private int count;

        public int Count => count;

        public override Task CommandFailedAsync(DbCommand command, CommandErrorEventData eventData, CancellationToken cancellationToken = default)
        {
            if (eventData.Exception is MySqlException { Number: 1213 })
            {
                Interlocked.Increment(ref count);
            }

            return Task.CompletedTask;
        }
    }
}