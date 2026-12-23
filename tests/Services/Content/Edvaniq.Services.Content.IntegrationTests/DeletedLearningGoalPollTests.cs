using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

using Edvaniq.BuildingBlocks.Messaging;
using Edvaniq.Services.Content.Application;
using Edvaniq.Services.Content.Contracts;
using Edvaniq.Services.Content.Domain;
using Edvaniq.Services.Content.Infrastructure;
using Edvaniq.Testing;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Edvaniq.Services.Content.IntegrationTests;

// #540: what Planning lists as deleted goes, nothing else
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
        var document = await SeedAsync(alice, goal);
        await SeedAsync(alice, other);
        service.DeletedGoals.Delete(alice, goal, DateTime.UtcNow.AddDays(-29), deleteOwnCards);
        service.DeletedGoals.Delete(alice, goal, DateTime.UtcNow, !deleteOwnCards);

        await RunAsync();
        await RunAsync();

        Assert.Equal((0, 1), (Count(alice, goal), Count(alice, other)));
        Assert.Equal(new DocumentDeleted(alice, document, goal, deleteOwnCards ?? false), Assert.Single(Events(alice)));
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

    private async Task<Guid> SeedAsync(string user, Guid goal)
    {
        using var scope = service.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ContentDbContext>();
        var document = Document.Paste(user, goal, null, TestTexts.Lesson, DateTime.UtcNow);
        db.Documents.Add(document);
        await db.SaveChangesAsync(Cancel);
        return document.Id;
    }

    private int Count(string user, Guid goal) =>
        Query(db => db.Documents.IgnoreQueryFilters().Count(document => document.OwnerId == user && document.LearningGoalId == goal));

    private List<DocumentDeleted> Events(string user)
    {
        var subject = EventRoute.For(typeof(DocumentDeleted)).Subject;
        return [.. Query(db => db.Set<OutboxMessage>().Where(message => message.Subject == subject && message.Payload.Contains(user)).ToList())
            .Select(message => JsonSerializer.Deserialize<DocumentDeleted>(message.Payload, JsonSerializerOptions.Web)!)];
    }

    private T Query<T>(Func<ContentDbContext, T> query)
    {
        using var scope = service.Services.CreateScope();
        return query(scope.ServiceProvider.GetRequiredService<ContentDbContext>());
    }

    private static string NewUser() => $"alice-{Guid.NewGuid():N}";

    private sealed class Recorder : IDeletedLearningGoals
    {
        public List<Guid> Deleted { get; } = [];

        public Guid? Failing { get; set; }

        public Task DeleteAsync(string ownerId, Guid learningGoalId, bool deleteOwnCards, CancellationToken cancellationToken)
        {
            if (learningGoalId == Failing)
            {
                throw new InvalidOperationException("The database is gone.");
            }

            Deleted.Add(learningGoalId);
            return Task.CompletedTask;
        }

        public Task<int> SweepAsync(string ownerId, Guid learningGoalId, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}