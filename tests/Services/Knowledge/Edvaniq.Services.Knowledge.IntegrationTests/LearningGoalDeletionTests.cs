using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

using Edvaniq.BuildingBlocks.Application;
using Edvaniq.BuildingBlocks.Messaging;
using Edvaniq.Services.Content.Contracts;
using Edvaniq.Services.Knowledge.Application;
using Edvaniq.Services.Knowledge.Contracts;
using Edvaniq.Services.Knowledge.Domain;
using Edvaniq.Services.Knowledge.Infrastructure;
using Edvaniq.Testing;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Edvaniq.Services.Knowledge.IntegrationTests;

// #541: a deleted learning goal takes all its topics along, and nothing brings them back
public sealed class LearningGoalDeletionTests(ServiceFactory service) : IClassFixture<ServiceFactory>
{
    private static readonly string Changed = EventRoute.For(typeof(TopicsChanged)).Subject;

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DeletedGoal_LosesAllItsTopics_AndNamesThemOnce(bool deleteOwnCards)
    {
        var alice = NewUser();
        var goal = Guid.NewGuid();
        var analysis = Analysis(alice, goal);
        await HandleAsync(analysis);
        Assert.Equal(HttpStatusCode.Created, await SendAsync(service, alice, HttpMethod.Post, "/topics", new { name = "Eigenes", learningGoalId = goal }));
        var topics = TopicsOf(alice, goal);
        var before = Events(alice).Count;

        Assert.True(await DeleteAsync(alice, goal, deleteOwnCards));

        Assert.Equal(4, topics.Count);
        Assert.Empty(TopicsOf(alice, goal));
        Assert.Equal((0, 0), MaterialOf(analysis.DocumentId));
        var changed = Assert.Single(Events(alice)[before..]);
        Assert.Equal(goal, changed.LearningGoalId);
        Assert.Empty(changed.TopicIds);
        Assert.Empty(changed.HiddenTopicIds);
        Assert.Equal(
            topics.Select(topic => new DeletedTopic(topic.Id, deleteOwnCards)).OrderBy(topic => topic.TopicId),
            changed.DeletedTopics!.OrderBy(topic => topic.TopicId));
    }

    [Fact]
    public async Task OtherGoalsAndUsers_KeepTheirTopics()
    {
        var (alice, bob) = (NewUser(), NewUser());
        var (goal, other) = (Guid.NewGuid(), Guid.NewGuid());
        var (kept, ofBob) = (Analysis(alice, other), Analysis(bob, goal));
        await HandleAsync(Analysis(alice, goal));
        await HandleAsync(kept);
        await HandleAsync(ofBob);

        await DeleteAsync(alice, goal);

        Assert.Equal(3, TopicsOf(alice, other).Count);
        Assert.Equal(3, TopicsOf(bob, goal).Count);
        Assert.Equal((3, 1), MaterialOf(kept.DocumentId));
        Assert.Equal((3, 1), MaterialOf(ofBob.DocumentId));
        Assert.Single(Events(bob));
    }

    [Fact]
    public async Task SecondDeletion_ChangesNothing_AndKeepsTheFirstChoice()
    {
        var alice = NewUser();
        var goal = Guid.NewGuid();
        await HandleAsync(Analysis(alice, goal));
        await DeleteAsync(alice, goal, deleteOwnCards: false);
        var events = Events(alice).Count;

        Assert.False(await DeleteAsync(alice, goal, deleteOwnCards: true));

        Assert.False(MarkerOf(alice, goal)!.DeleteOwnCards);
        Assert.Equal(events, Events(alice).Count);
    }

    [Fact]
    public async Task GoalWithoutTopics_IsRemembered_AndAnnouncesNothing()
    {
        var alice = NewUser();
        var goal = Guid.NewGuid();

        Assert.True(await DeleteAsync(alice, goal));
        await HandleAsync(Analysis(alice, goal));

        Assert.Empty(TopicsOf(alice, goal));
        Assert.Empty(Events(alice));
    }

    // The save of the analysis loses, the next delivery finds the goal deleted
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnalysisDuringTheDeletion_Loses_AndBringsNothingBack(bool goalHasTopics)
    {
        var alice = NewUser();
        var goal = Guid.NewGuid();
        if (goalHasTopics)
        {
            await HandleAsync(Analysis(alice, goal));
        }

        var late = Analysis(alice, goal);
        using var analysis = service.Services.CreateScope();
        await HandlerIn(analysis).HandleAsync(late, Cancel);
        await DeleteAsync(alice, goal);
        await Assert.ThrowsAsync<MessageNotReadyException>(() => DbIn(analysis).SaveChangesAsync(Cancel));
        var events = Events(alice).Count;
        await HandleAsync(late);

        Assert.Empty(TopicsOf(alice, goal));
        Assert.Equal((0, 0), MaterialOf(late.DocumentId));
        Assert.Equal(events, Events(alice).Count);
    }

    [Fact]
    public async Task ChangesToAGoneTopic_AreNotFound_AndBringNothingBack()
    {
        var alice = NewUser();
        var goal = Guid.NewGuid();
        await HandleAsync(Analysis(alice, goal));
        var topic = TopicsOf(alice, goal).Single(topic => !topic.IsSubtopic).Id;
        await DeleteAsync(alice, goal);
        var events = Events(alice).Count;

        foreach (var (method, path, body) in Changes(goal, topic))
        {
            Assert.Equal(HttpStatusCode.NotFound, await SendAsync(service, alice, method, path, body));
        }

        Assert.Empty(TopicsOf(alice, goal));
        Assert.Equal(events, Events(alice).Count);
    }

    // The goal goes before the change asks for it, or right before the change saves
    [Theory]
    [InlineData(0, true)]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(1, false)]
    [InlineData(2, true)]
    [InlineData(2, false)]
    [InlineData(3, true)]
    [InlineData(3, false)]
    public async Task ChangeDuringTheDeletion_IsNotFound_AndBringsNothingBack(int change, bool beforeTheSave)
    {
        var alice = NewUser();
        var goal = Guid.NewGuid();
        await HandleAsync(Analysis(alice, goal));
        var topic = TopicsOf(alice, goal).Single(topic => !topic.IsSubtopic).Id;
        var (method, path, body) = Changes(goal, topic).ElementAt(change);
        var deletion = new Interruption(beforeTheSave, () => DeleteAsync(alice, goal));
        await using var host = InterruptedBy(deletion);

        Assert.Equal(HttpStatusCode.NotFound, await SendAsync(host, alice, method, path, body));

        Assert.True(deletion.Done);
        Assert.Empty(TopicsOf(alice, goal));
        Assert.Empty(Events(alice)[^1].TopicIds);
        Assert.Equal(3, Events(alice)[^1].DeletedTopics!.Count);
    }

    // #540: Content deletes the documents of the goal at the same time
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DocumentDeletedDuringTheDeletion_TriesAgain_AndNoTopicIsNamedTwice(bool beforeTheSave)
    {
        var alice = NewUser();
        var goal = Guid.NewGuid();
        var analysis = Analysis(alice, goal);
        await HandleAsync(analysis);
        var deletion = new Interruption(beforeTheSave, () => DeleteAsync(alice, goal, deleteOwnCards: true));
        await using var host = InterruptedBy(deletion);
        var deleted = new DocumentDeleted(alice, analysis.DocumentId, goal, true);

        using var first = host.Services.CreateScope();
        await DeletionHandlerIn(first).HandleAsync(deleted, Cancel);
        await Assert.ThrowsAsync<MessageNotReadyException>(() => DbIn(first).SaveChangesAsync(Cancel));
        using var next = service.Services.CreateScope();
        await DeletionHandlerIn(next).HandleAsync(deleted, Cancel);
        await DbIn(next).SaveChangesAsync(Cancel);

        Assert.True(deletion.Done);
        Assert.Empty(TopicsOf(alice, goal));
        Assert.Equal(3, Events(alice).SelectMany(changed => changed.DeletedTopics!).Count());
    }

    // What a deploy or a restore may leave behind
    [Fact]
    public async Task Sweep_RemovesTopicsFoundLater_WithTheUsersChoice_Once()
    {
        var alice = NewUser();
        var (goal, young) = (Guid.NewGuid(), Guid.NewGuid());
        var (left, waiting) = (Topic.Create(alice, goal, "Zelle", Seed.Now), Topic.Create(alice, young, "Genetik", Seed.Now));
        await service.AddAsync(left, waiting);
        await MarkAsync(
            DeletedLearningGoal.Of(alice, goal, DateTime.UtcNow - DeletedLearningGoalSweep.SweepAfter - TimeSpan.FromSeconds(5), deleteOwnCards: true),
            DeletedLearningGoal.Of(alice, young, DateTime.UtcNow, deleteOwnCards: true));

        await Sweep.RunOnceAsync(Cancel);
        await Sweep.RunOnceAsync(Cancel);

        Assert.Empty(TopicsOf(alice, goal));
        Assert.Single(TopicsOf(alice, young));
        Assert.Equal([new DeletedTopic(left.Id, true)], Assert.Single(Events(alice)).DeletedTopics);
        Assert.Equal((true, false), (MarkerOf(alice, goal)!.Swept, MarkerOf(alice, young)!.Swept));
    }

    [Fact]
    public async Task Sweep_ForgetsAGoal_AfterThirtyDays()
    {
        var alice = NewUser();
        var (old, recent) = (Guid.NewGuid(), Guid.NewGuid());
        await service.AddAsync(Topic.Create(alice, old, "Zelle", Seed.Now), Topic.Create(alice, recent, "Genetik", Seed.Now));
        await MarkAsync(
            DeletedLearningGoal.Of(alice, old, DateTime.UtcNow.AddDays(-31), deleteOwnCards: false),
            DeletedLearningGoal.Of(alice, recent, DateTime.UtcNow.AddDays(-29), deleteOwnCards: false));

        await Sweep.RunOnceAsync(Cancel);

        Assert.Null(MarkerOf(alice, old));
        Assert.NotNull(MarkerOf(alice, recent));
        Assert.Equal([recent], Query(db => db.TopicSets.IgnoreQueryFilters().Where(set => set.OwnerId == alice).Select(set => set.LearningGoalId).ToList()));
    }

    [Fact]
    public async Task TopicsWithoutAGoal_CannotBeDeletedAsOne() =>
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => DeleteAsync(NewUser(), Guid.Empty));

    private WebApplicationFactory<Program> InterruptedBy(Interruption deletion) =>
        service.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            var inner = services.Single(entry => entry.ServiceType == typeof(ITopicState)).ImplementationType!;
            services.AddScoped<ITopicState>(provider =>
                new InterruptedState((ITopicState)ActivatorUtilities.CreateInstance(provider, inner), deletion));
        }));

    private static DocumentDeletedHandler DeletionHandlerIn(IServiceScope scope) =>
        ActivatorUtilities.CreateInstance<DocumentDeletedHandler>(scope.ServiceProvider);

    private DeletedLearningGoalSweep Sweep => service.Services.GetServices<IHostedService>().OfType<DeletedLearningGoalSweep>().Single();

    private static IEnumerable<(HttpMethod Method, string Path, object? Body)> Changes(Guid goal, Guid topic) =>
    [
        (HttpMethod.Patch, $"/topics/{topic}", new { name = "Zellbiologie" }),
        (HttpMethod.Put, $"/topics/{topic}/hidden", null),
        (HttpMethod.Post, "/topics", new { name = "Neu", parentId = topic }),
        (HttpMethod.Post, "/topics", new { name = "Neu", learningGoalId = goal }),
    ];

    private async Task<bool> DeleteAsync(string user, Guid goal, bool deleteOwnCards = false)
    {
        using var scope = service.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<IDeletedLearningGoals>().DeleteAsync(user, goal, deleteOwnCards, Cancel);
    }

    // What the consumer does: a scope, the handler, one save.
    private async Task HandleAsync(DocumentAnalyzed analysis)
    {
        using var scope = service.Services.CreateScope();
        await HandlerIn(scope).HandleAsync(analysis, Cancel);
        await DbIn(scope).SaveChangesAsync(Cancel);
    }

    private async Task MarkAsync(params DeletedLearningGoal[] goals)
    {
        using var scope = service.Services.CreateScope();
        DbIn(scope).DeletedLearningGoals.AddRange(goals);
        await DbIn(scope).SaveChangesAsync(Cancel);
    }

    private static async Task<HttpStatusCode> SendAsync(
        WebApplicationFactory<Program> host, string user, HttpMethod method, string path, object? body)
    {
        using var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Create(user));
        using var request = new HttpRequestMessage(method, path) { Content = body is null ? null : JsonContent.Create(body) };
        using var response = await client.SendAsync(request, Cancel);
        return response.StatusCode;
    }

    // Three topics, a section each, one key term
    private static DocumentAnalyzed Analysis(string user, Guid goal)
    {
        var section = Guid.NewGuid();
        return new(
            user,
            Guid.NewGuid(),
            [
                new("Zelle", null, [section], [new("Zelle", section, "Die Zelle ist die kleinste Einheit des Lebens.")]),
                new("Zellkern", 0, [Guid.NewGuid()]),
                new("Membran", 0, [Guid.NewGuid()]),
            ],
            goal);
    }

    private static DocumentAnalyzedHandler HandlerIn(IServiceScope scope) =>
        ActivatorUtilities.CreateInstance<DocumentAnalyzedHandler>(scope.ServiceProvider);

    private static KnowledgeDbContext DbIn(IServiceScope scope) => scope.ServiceProvider.GetRequiredService<KnowledgeDbContext>();

    private List<Topic> TopicsOf(string user, Guid goal) =>
        Query(db => db.Topics.IgnoreQueryFilters().AsNoTracking().Where(topic => topic.OwnerId == user && topic.LearningGoalId == goal).ToList());

    private (int Sections, int Terms) MaterialOf(Guid document) =>
        (Query(db => db.TopicSections.IgnoreQueryFilters().Count(section => section.DocumentId == document)),
         Query(db => db.KeyTerms.IgnoreQueryFilters().Count(term => term.DocumentId == document)));

    private DeletedLearningGoal? MarkerOf(string user, Guid goal) =>
        Query(db => db.DeletedLearningGoals.IgnoreQueryFilters().AsNoTracking().SingleOrDefault(item => item.OwnerId == user && item.LearningGoalId == goal));

    private List<TopicsChanged> Events(string user) =>
        [.. Query(db => db.Set<OutboxMessage>().Where(message => message.Subject == Changed).OrderBy(message => message.Id).ToList())
            .Select(message => JsonSerializer.Deserialize<TopicsChanged>(message.Payload, JsonSerializerOptions.Web)!)
            .Where(changed => changed.UserId == user)];

    private T Query<T>(Func<KnowledgeDbContext, T> query)
    {
        using var scope = service.Services.CreateScope();
        return query(DbIn(scope));
    }

    private static string NewUser() => $"alice-{Guid.NewGuid():N}";

    private sealed class Interruption(bool beforeTheSave, Func<Task> deletion)
    {
        public bool Done { get; private set; }

        public async Task RunAsync(bool atTheSave)
        {
            if (!Done && atTheSave == beforeTheSave)
            {
                Done = true;
                await deletion();
            }
        }
    }

    // The event is the last thing a change works out, so its state is read right before the save
    private sealed class InterruptedState(ITopicState inner, Interruption interruption) : ITopicState
    {
        public async Task<IReadOnlyList<TopicInState>> TopicsAsync(string ownerId, Guid learningGoalId, CancellationToken cancellationToken)
        {
            var topics = await inner.TopicsAsync(ownerId, learningGoalId, cancellationToken);
            await interruption.RunAsync(atTheSave: true);
            return topics;
        }

        public async Task TouchAsync(string ownerId, Guid learningGoalId, CancellationToken cancellationToken)
        {
            await interruption.RunAsync(atTheSave: false);
            await inner.TouchAsync(ownerId, learningGoalId, cancellationToken);
        }
    }
}