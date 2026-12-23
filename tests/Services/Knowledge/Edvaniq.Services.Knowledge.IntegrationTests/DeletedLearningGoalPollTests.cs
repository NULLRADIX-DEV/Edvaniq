using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

using Edvaniq.BuildingBlocks.Messaging;
using Edvaniq.Services.Content.Contracts;
using Edvaniq.Services.Knowledge.Application;
using Edvaniq.Services.Knowledge.Contracts;
using Edvaniq.Services.Knowledge.Infrastructure;
using Edvaniq.Testing;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Edvaniq.Services.Knowledge.IntegrationTests;

// #541: what Planning lists as deleted goes, nothing else
public sealed class DeletedLearningGoalPollTests(ServiceFactory service) : IClassFixture<ServiceFactory>
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [InlineData(null)]
    public async Task ListedGoal_IsDeletedOnce_WithTheUsersChoice(bool? deleteOwnCards)
    {
        var (alice, goal, other) = (NewUser(), Guid.NewGuid(), Guid.NewGuid());
        await SeedAsync(alice, goal);
        await SeedAsync(alice, other);
        var topic = Query(db => db.Topics.IgnoreQueryFilters().Single(item => item.OwnerId == alice && item.LearningGoalId == goal).Id);
        service.DeletedGoals.Delete(alice, goal, DateTime.UtcNow.AddDays(-29), deleteOwnCards);
        service.DeletedGoals.Delete(alice, goal, DateTime.UtcNow, !deleteOwnCards);

        await RunAsync();
        await RunAsync();

        Assert.Equal((0, 1), (Count(alice, goal), Count(alice, other)));
        var deleted = Assert.Single(Events(alice), changed => changed.DeletedTopics is { Count: > 0 });
        Assert.Equal(goal, deleted.LearningGoalId);
        Assert.Equal(new DeletedTopic(topic, deleteOwnCards ?? false), Assert.Single(deleted.DeletedTopics!));
    }

    // 404 too: a goal is only gone if the list says so
    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task WithoutAList_NothingIsDeleted(HttpStatusCode status)
    {
        var (alice, goal) = (NewUser(), Guid.NewGuid());
        await SeedAsync(alice, goal);
        service.DeletedGoals.Delete(alice, goal, DateTime.UtcNow);

        service.DeletedGoals.Status = status;
        await Assert.ThrowsAsync<HttpRequestException>(RunAsync);
        Assert.Equal(1, Count(alice, goal));

        service.DeletedGoals.Status = HttpStatusCode.OK;
        await RunAsync();
        Assert.Equal(0, Count(alice, goal));
    }

    [Fact]
    public async Task Rounds_StartThirtyDaysBack_ThenOverlapByFiveMinutes()
    {
        var time = new TestTime();
        var (start, planning) = (time.GetUtcNow().UtcDateTime, new DeletedGoalsStub("test"));
        var poll = PollOf(planning, new Recorder(), time);

        await poll.RunOnceAsync(Cancel);
        time.Advance(TimeSpan.FromSeconds(30));
        await poll.RunOnceAsync(Cancel);
        time.Advance(TimeSpan.FromSeconds(30));
        planning.Status = HttpStatusCode.ServiceUnavailable;
        await Assert.ThrowsAsync<HttpRequestException>(() => poll.RunOnceAsync(Cancel));
        time.Advance(TimeSpan.FromHours(2));
        planning.Status = HttpStatusCode.OK;
        await poll.RunOnceAsync(Cancel);

        // The failed round doesn't count, the last one asks from the second on
        Assert.Equal(
            [start.AddDays(-30), start.AddMinutes(-5), start.AddSeconds(30).AddMinutes(-5), start.AddSeconds(30).AddMinutes(-5)],
            planning.Asked);
    }

    [Fact]
    public async Task FailedGoal_StopsNoOther_AndComesAgain()
    {
        var time = new TestTime();
        var (start, planning, deletion) = (time.GetUtcNow().UtcDateTime, new DeletedGoalsStub("test"), new Recorder());
        var (failing, other) = (Guid.NewGuid(), Guid.NewGuid());
        planning.Delete("alice", failing, start);
        planning.Delete("alice", other, start);
        deletion.Failing = failing;
        var poll = PollOf(planning, deletion, time);

        await poll.RunOnceAsync(Cancel);
        Assert.Equal([other], deletion.Deleted);
        time.Advance(TimeSpan.FromHours(2));
        deletion.Failing = null;
        await poll.RunOnceAsync(Cancel);

        Assert.Equal([other, failing, other], deletion.Deleted);
        Assert.Equal([start.AddDays(-30), start.AddHours(2).AddDays(-30)], planning.Asked);
    }

    // #1243: only what is saved counts
    [Fact]
    public async Task Confirmation_ComesAfterTheSecondLook_WithTheDataGone()
    {
        var (alice, goal) = (NewUser(), Guid.NewGuid());
        await SeedAsync(alice, goal);
        service.DeletedGoals.Delete(alice, goal, DateTime.UtcNow, confirmed: false);
        var left = -1;
        service.DeletedGoals.Confirming = id => left = id == goal ? Count(alice, goal) : left;

        await RunAsync();
        await RunAsync();
        Assert.Equal(0, Count(alice, goal));
        Assert.DoesNotContain(goal, service.DeletedGoals.Confirmed);

        await SeedAsync(alice, goal);
        await SweepLaterAsync(TimeSpan.FromMinutes(3));
        Assert.DoesNotContain(goal, service.DeletedGoals.Confirmed);
        await RunAsync();

        Assert.Contains(goal, service.DeletedGoals.Confirmed);
        Assert.Equal(0, left);
    }

    // Open in Planning for longer than this service remembers
    [Fact]
    public async Task ForgottenGoal_IsMarkedAgain_AndTakesNothingElse()
    {
        var (alice, bob, goal, newer) = (NewUser(), NewUser(), Guid.NewGuid(), Guid.NewGuid());
        service.DeletedGoals.Delete(alice, goal, DateTime.UtcNow.AddDays(-40), confirmed: false);
        await RunAsync();
        await SweepLaterAsync(TimeSpan.FromDays(31));
        Assert.False(IsMarked(alice, goal));
        await SeedAsync(alice, goal);
        await SeedAsync(alice, newer);
        await SeedAsync(bob, newer);

        await RunAsync();
        await SweepLaterAsync(TimeSpan.FromMinutes(3));
        await RunAsync();

        Assert.True(IsMarked(alice, goal));
        Assert.Contains(goal, service.DeletedGoals.Confirmed);
        Assert.Equal((0, 1, 1), (Count(alice, goal), Count(alice, newer), Count(bob, newer)));
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task RefusedConfirmation_ComesAgain(HttpStatusCode status)
    {
        var time = new TestTime();
        var (planning, goal) = (new DeletedGoalsStub("test") { ConfirmStatus = status }, Guid.NewGuid());
        planning.Delete("alice", goal, time.GetUtcNow().UtcDateTime, confirmed: false);
        var poll = PollOf(planning, new Recorder { Swept = true }, time);

        await poll.RunOnceAsync(Cancel);
        await poll.RunOnceAsync(Cancel);

        Assert.Equal([goal, goal], planning.Confirmed);
    }

    // Failed, still waiting for the second look, confirmed before
    [Theory]
    [InlineData(true, true, false)]
    [InlineData(false, false, false)]
    [InlineData(false, true, true)]
    [InlineData(false, true, null)]
    public async Task NothingToConfirm_SendsNothing(bool fails, bool swept, bool? confirmed)
    {
        var time = new TestTime();
        var (planning, goal) = (new DeletedGoalsStub("test"), Guid.NewGuid());
        planning.Delete("alice", goal, time.GetUtcNow().UtcDateTime, confirmed: confirmed);

        await PollOf(planning, new Recorder { Swept = swept, Failing = fails ? goal : null }, time).RunOnceAsync(Cancel);

        Assert.Empty(planning.Confirmed);
    }

    private async Task SweepLaterAsync(TimeSpan later)
    {
        var time = new TestTime();
        time.Advance(later);
        await ActivatorUtilities.CreateInstance<DeletedLearningGoalSweep>(service.Services, time).RunOnceAsync(Cancel);
    }

    private bool IsMarked(string user, Guid goal) =>
        Query(db => db.DeletedLearningGoals.IgnoreQueryFilters().Any(marker => marker.OwnerId == user && marker.LearningGoalId == goal));

    // A restarted service, it asks for the whole thirty days
    private Task RunAsync() =>
        ActivatorUtilities.CreateInstance<DeletedLearningGoalPoll>(service.Services).RunOnceAsync(Cancel);

    private static DeletedLearningGoalPoll PollOf(DeletedGoalsStub planning, Recorder deletion, TimeProvider time)
    {
        var http = new HttpClient(planning) { BaseAddress = new Uri("http://planning-api") };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.CreateForClient("test"));
        var services = new ServiceCollection()
            .AddSingleton(new PlanningDeletedGoals(http))
            .AddSingleton<IDeletedLearningGoals>(deletion)
            .BuildServiceProvider();
        return new(services.GetRequiredService<IServiceScopeFactory>(), time, NullLogger<DeletedLearningGoalPoll>.Instance);
    }

    // One analyzed document with one topic
    private async Task SeedAsync(string user, Guid goal)
    {
        using var scope = service.Services.CreateScope();
        await ActivatorUtilities.CreateInstance<DocumentAnalyzedHandler>(scope.ServiceProvider)
            .HandleAsync(new DocumentAnalyzed(user, Guid.NewGuid(), [new("Zelle", null, [Guid.NewGuid()])], goal), Cancel);
        await scope.ServiceProvider.GetRequiredService<KnowledgeDbContext>().SaveChangesAsync(Cancel);
    }

    private int Count(string user, Guid goal) =>
        Query(db => db.Topics.IgnoreQueryFilters().Count(topic => topic.OwnerId == user && topic.LearningGoalId == goal));

    private List<TopicsChanged> Events(string user)
    {
        var subject = EventRoute.For(typeof(TopicsChanged)).Subject;
        return [.. Query(db => db.Set<OutboxMessage>().Where(message => message.Subject == subject && message.Payload.Contains(user)).ToList())
            .Select(message => JsonSerializer.Deserialize<TopicsChanged>(message.Payload, JsonSerializerOptions.Web)!)];
    }

    private T Query<T>(Func<KnowledgeDbContext, T> query)
    {
        using var scope = service.Services.CreateScope();
        return query(scope.ServiceProvider.GetRequiredService<KnowledgeDbContext>());
    }

    private static string NewUser() => $"alice-{Guid.NewGuid():N}";

    private sealed class Recorder : IDeletedLearningGoals
    {
        public List<Guid> Deleted { get; } = [];

        public Guid? Failing { get; set; }

        public bool Swept { get; init; }

        public Task<bool> IsDeletedAsync(string ownerId, Guid learningGoalId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<bool> DeleteAsync(string ownerId, Guid learningGoalId, bool deleteOwnCards, CancellationToken cancellationToken)
        {
            if (learningGoalId == Failing)
            {
                throw new InvalidOperationException("The database is gone.");
            }

            Deleted.Add(learningGoalId);
            return Task.FromResult(true);
        }

        public Task<bool> IsSweptAsync(string ownerId, Guid learningGoalId, CancellationToken cancellationToken) => Task.FromResult(Swept);

        public Task<int> SweepAsync(string ownerId, Guid learningGoalId, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}