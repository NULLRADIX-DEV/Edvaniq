using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;

using Edvaniq.BuildingBlocks.Messaging;
using Edvaniq.Services.Content.Api;
using Edvaniq.Services.Content.Application;
using Edvaniq.Services.Content.Contracts;
using Edvaniq.Services.Content.Domain;
using Edvaniq.Services.Content.Infrastructure;
using Edvaniq.Testing;

using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Services.Content.IntegrationTests;

// #411, #557, A93: every account gets a demo without a single AI call, one at a time
public sealed class DemoTests(ServiceFactory service) : IClassFixture<ServiceFactory>
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Demo_IsAnalyzed_FromItsAnswers_WithoutAnyAiCall()
    {
        var alice = NewUser();
        using var client = ClientFor(alice, testDouble: false);
        var ai = new NoAi();
        await PauseAsync(true);

        var demo = await CreateAsync(client, alice, HttpStatusCode.Created);
        Assert.Equal(new MaterialDto("Edvaniq-Team", "CC0-1.0"), demo.Material);
        Assert.Equal(DemoMaterial.Documents.Select(document => document.Title), demo.Documents.Select(document => document.Title));
        Assert.All(demo.Documents, document => Assert.Equal("demo", document.Origin));
        Assert.Equal(service.Planning.GoalOf(alice), demo.LearningGoalId);

        var topics = await AnalyzeAsync(demo, ai);

        Assert.Equal(DemoReplay.Topics.Count, topics.Count);
        foreach (var document in demo.Documents)
        {
            var stored = Query(db => db.Documents.IgnoreQueryFilters().AsNoTracking().Single(item => item.Id == document.Id));
            Assert.Equal((DocumentStatus.Ready, DocumentOrigin.Demo), (stored.Status, stored.Origin));
            Assert.All(await OutboxAsync<ItemsGenerated>(document.Id), items => Assert.True(items.Items.Count >= QuestionGeneration.MinTarget));
        }

        var topic = topics[0];
        service.Material.Give(alice, topic.Id, [.. topic.SectionIds.Select(section => (demo.Documents[0].Id, section))]);
        using (var requested = await client.PostAsync($"/topics/{topic.Id}/summaries/standard", null, Cancel))
        {
            Assert.Equal(HttpStatusCode.Accepted, requested.StatusCode);
        }

        await ActivatorUtilities.CreateInstance<SummaryWriter>(service.Services, (IChatClient)ai).WriteWaitingAsync(Cancel);
        using (var requested = await client.PostAsync($"/topics/{topic.Id}/cards", null, Cancel))
        {
            Assert.Equal(HttpStatusCode.Accepted, requested.StatusCode);
        }

        await ActivatorUtilities.CreateInstance<CardWriter>(service.Services, (IChatClient)ai).WriteWaitingAsync(Cancel);
        await PauseAsync(false);
        var cards = Query(db => db.CardRequests.IgnoreQueryFilters().AsNoTracking().Single(request => request.TopicId == topic.Id));
        Assert.Equal(CardRequestStatus.Ready, cards.Status);
        Assert.InRange(cards.NewCards!.Value, QuestionGeneration.MinCards, QuestionGeneration.MaxCards);
        Assert.Equal(SummaryStatus.Ready, Query(db => db.TopicSummaries.IgnoreQueryFilters().Single(summary => summary.TopicId == topic.Id)).Status);

        var ids = demo.Documents.Select(document => document.Id).ToList();
        Assert.Equal(0, ai.Calls);
        Assert.False(Query(db => db.AiAttempts.IgnoreQueryFilters().Any(attempt => ids.Contains(attempt.DocumentId))));
        Assert.False(Query(db => db.GenerationCharges.IgnoreQueryFilters().Any(charge => ids.Contains(charge.DocumentId))));
    }

    [Fact]
    public async Task SecondRequest_GivesTheSameDemo_AndGetFindsIt()
    {
        var alice = NewUser();
        using var client = ClientFor(alice, testDouble: true);
        using (var none = await client.GetAsync("/demo", Cancel))
        {
            Assert.Equal(HttpStatusCode.NotFound, none.StatusCode);
        }

        var first = await CreateAsync(client, alice, HttpStatusCode.Created);
        var second = await CreateAsync(client, alice, HttpStatusCode.OK);
        var found = await client.GetFromJsonAsync<DemoDto>("/demo", Cancel);

        Assert.Equal(first.Documents.Select(document => document.Id), second.Documents.Select(document => document.Id));
        Assert.Equal(first.Documents.Select(document => document.Id), found!.Documents.Select(document => document.Id));
        Assert.Equal(DemoMaterial.Documents.Count, Query(db => db.Documents.IgnoreQueryFilters().Count(document => document.OwnerId == alice)));
    }

    // A goal that isn't the user's is none
    [Fact]
    public async Task EveryAccount_MakesAndDeletesADemo_OnlyTheResetNeedsTheRight()
    {
        var bob = NewUser();
        var carol = NewUser();
        using var plain = ClientFor(bob, testDouble: false);
        using var foreign = ClientFor(NewUser(), testDouble: false);
        await using var named = service.WithWebHostBuilder(builder => builder.UseSetting("Demo:Accounts:0", carol));
        using var carols = named.CreateClient();
        carols.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Create(carol));

        await CreateAsync(plain, bob, HttpStatusCode.Created);
        await CreateAsync(carols, carol, HttpStatusCode.Created);
        using var otherGoal = await foreign.PostAsJsonAsync("/demo", new { learningGoalId = service.Planning.GoalOf(bob) }, Cancel);
        using var refused = await plain.PostAsync("/demo/reset", null, Cancel);
        using var reset = await carols.PostAsync("/demo/reset", null, Cancel);
        using var deleted = await plain.DeleteAsync("/demo", Cancel);

        Assert.Equal(HttpStatusCode.NotFound, otherGoal.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Equal(DemoEndpoints.ResetNotAllowed, (await refused.Content.ReadFromJsonAsync<JsonElement>(Cancel)).GetProperty("title").GetString());
        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.NoContent), (reset.StatusCode, deleted.StatusCode));
        Assert.False(Query(db => db.Documents.IgnoreQueryFilters().Any(document => document.OwnerId == bob)));
    }

    // Planning no longer has the goal, Content has not cleaned up yet
    [Fact]
    public async Task ClickRightAfterTheGoalIsDeleted_MakesANewDemo_ThatOutlivesThePoll()
    {
        var alice = NewUser();
        using var client = ClientFor(alice, testDouble: false);
        var old = await CreateAsync(client, alice, HttpStatusCode.Created, service.Planning.AnotherGoalOf(alice));
        service.Planning.Forget(old.LearningGoalId);

        var fresh = await CreateAsync(client, alice, HttpStatusCode.Created);
        service.DeletedGoals.Delete(alice, old.LearningGoalId, DateTime.UtcNow);
        await ActivatorUtilities.CreateInstance<DeletedLearningGoalPoll>(service.Services).RunOnceAsync(Cancel);

        var found = await client.GetFromJsonAsync<DemoDto>("/demo", Cancel);
        Assert.Equal(service.Planning.GoalOf(alice), found!.LearningGoalId);
        Assert.Equal(DemoMaterial.Documents.Count, found.Documents.Length);
        Assert.Equal(fresh.Documents.Select(document => document.Id), found.Documents.Select(document => document.Id));
        Assert.Equal(fresh.Documents.Select(document => document.Id).Order(), DocumentsOf(alice).Order());
    }

    // Every tab made a goal of its own first
    [Fact]
    public async Task ClicksAtTheSameTime_RightAfterTheGoalIsDeleted_MakeOneDemo()
    {
        var alice = NewUser();
        var clients = Enumerable.Range(0, 4).Select(_ => ClientFor(alice, testDouble: false)).ToList();
        var old = await CreateAsync(clients[0], alice, HttpStatusCode.Created, service.Planning.AnotherGoalOf(alice));
        service.Planning.Forget(old.LearningGoalId);

        var responses = await Task.WhenAll(clients.Select(client =>
            client.PostAsJsonAsync("/demo", new { learningGoalId = service.Planning.AnotherGoalOf(alice) }, Cancel)));

        Assert.All(responses, response => Assert.True(response.StatusCode is HttpStatusCode.Created or HttpStatusCode.OK, response.StatusCode.ToString()));
        Assert.Single(responses, response => response.StatusCode == HttpStatusCode.Created);
        var demos = await Task.WhenAll(responses.Select(response => response.Content.ReadFromJsonAsync<DemoDto>(Cancel)));
        Assert.NotEqual(old.LearningGoalId, demos[0]!.LearningGoalId);
        Assert.All(demos, demo => Assert.Equal(demos[0]!.Documents.Select(document => document.Id), demo!.Documents.Select(document => document.Id)));
        Assert.Equal(old.Documents.Concat(demos[0]!.Documents).Select(document => document.Id).Order(), DocumentsOf(alice).Order());
        Assert.Equal(demos[0]!.LearningGoalId, Query(db => db.DemoGoals.IgnoreQueryFilters().Single(goal => goal.OwnerId == alice)).LearningGoalId);
        foreach (var item in responses.Cast<IDisposable>().Concat(clients))
        {
            item.Dispose();
        }
    }

    // Else the user would be stuck with an empty demo
    [Fact]
    public async Task DemoWithoutDocuments_MakesRoomForANewOne()
    {
        var alice = NewUser();
        using var client = ClientFor(alice, testDouble: false);
        var old = await CreateAsync(client, alice, HttpStatusCode.Created);
        foreach (var document in old.Documents)
        {
            using var deleted = await client.DeleteAsync($"/documents/{document.Id}", Cancel);
            Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        }

        var fresh = await CreateAsync(client, alice, HttpStatusCode.Created);

        Assert.Equal(DemoMaterial.Documents.Count, fresh.Documents.Length);
        Assert.Equal(fresh.Documents.Select(document => document.Id).Order(), DocumentsOf(alice).Order());
    }

    [Fact]
    public async Task PlanningDown_LeavesTheDemoAlone()
    {
        var alice = NewUser();
        using var client = ClientFor(alice, testDouble: false);
        var demo = await CreateAsync(client, alice, HttpStatusCode.Created);
        service.Planning.Down(alice);

        using var response = await client.PostAsJsonAsync("/demo", new { learningGoalId = service.Planning.AnotherGoalOf(alice) }, Cancel);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(DemoEndpoints.Unavailable, (await response.Content.ReadFromJsonAsync<JsonElement>(Cancel)).GetProperty("title").GetString());
        Assert.Equal(demo.Documents.Select(document => document.Id).Order(), DocumentsOf(alice).Order());
    }

    // #412: back to the start in the same goal. Only the demo documents go, each with DocumentDeleted, so the other
    // services drop what came of them; the user's own material stays.
    [Fact]
    public async Task Reset_PutsFreshDemoDocuments_IntoTheSameGoal_OthersStay()
    {
        var alice = NewUser();
        using var client = ClientFor(alice, testDouble: true);
        using (var none = await client.PostAsync("/demo/reset", null, Cancel))
        {
            Assert.Equal(HttpStatusCode.NotFound, none.StatusCode);
        }

        var first = await CreateAsync(client, alice, HttpStatusCode.Created);
        using (var pasted = await client.PostAsJsonAsync("/documents", new { text = TestTexts.Lesson, confirmation = "material-1" }, Cancel))
        {
            Assert.Equal(HttpStatusCode.Created, pasted.StatusCode);
        }

        using var reset = await client.PostAsync("/demo/reset", null, Cancel);
        Assert.Equal(HttpStatusCode.OK, reset.StatusCode);
        var second = (await reset.Content.ReadFromJsonAsync<DemoDto>(Cancel))!;
        await AnalyzeAsync(second, new NoAi());

        Assert.Equal(first.LearningGoalId, second.LearningGoalId);
        Assert.Equal(DemoMaterial.Documents.Select(document => document.Title), second.Documents.Select(document => document.Title));
        Assert.Empty(first.Documents.Select(document => document.Id).Intersect(second.Documents.Select(document => document.Id)));
        foreach (var document in first.Documents)
        {
            Assert.Single(await OutboxAsync<DocumentDeleted>(document.Id));
        }

        Assert.All(second.Documents, document =>
            Assert.Equal(DocumentStatus.Ready, Query(db => db.Documents.IgnoreQueryFilters().Single(item => item.Id == document.Id)).Status));
        Assert.Equal(1, Query(db => db.Documents.IgnoreQueryFilters().Count(document => document.OwnerId == alice && document.Origin == DocumentOrigin.Material)));
        Assert.Equal(DemoMaterial.Documents.Count, Query(db => db.Documents.IgnoreQueryFilters().Count(document => document.OwnerId == alice && document.Origin == DocumentOrigin.Demo)));
        Assert.Equal(second.Documents.Select(document => document.Id), (await client.GetFromJsonAsync<DemoDto>("/demo", Cancel))!.Documents.Select(document => document.Id));
    }

    // #414: requests at the same moment make one demo, the others get it back.
    [Fact]
    public async Task RequestsAtTheSameTime_MakeOneDemo()
    {
        var alice = NewUser();
        var clients = Enumerable.Range(0, 4).Select(_ => ClientFor(alice, testDouble: true)).ToList();

        var responses = await Task.WhenAll(clients.Select(client =>
            client.PostAsJsonAsync("/demo", new { learningGoalId = service.Planning.GoalOf(alice) }, Cancel)));
        var demos = await Task.WhenAll(responses.Select(response => response.Content.ReadFromJsonAsync<DemoDto>(Cancel)));

        Assert.Single(responses, response => response.StatusCode == HttpStatusCode.Created);
        Assert.All(responses, response => Assert.True(response.StatusCode is HttpStatusCode.Created or HttpStatusCode.OK, response.StatusCode.ToString()));
        Assert.All(demos, demo => Assert.Equal(demos[0]!.Documents.Select(document => document.Id), demo!.Documents.Select(document => document.Id)));
        Assert.Equal(DemoMaterial.Documents.Count, Query(db => db.Documents.IgnoreQueryFilters().Count(document => document.OwnerId == alice)));
        Assert.Equal(1, Query(db => db.DemoGoals.IgnoreQueryFilters().Count(goal => goal.OwnerId == alice)));
        foreach (var item in responses.Cast<IDisposable>().Concat(clients))
        {
            item.Dispose();
        }
    }

    // #414: a reset in the same goal makes new documents, which get ready like the first ones did: nothing of the
    // deleted documents' ids is in the way of the new events.
    [Fact]
    public async Task ResetInTheSameGoal_MakesNewDocuments_ThatGetReady()
    {
        var alice = NewUser();
        using var client = ClientFor(alice, testDouble: true);
        var first = await CreateAsync(client, alice, HttpStatusCode.Created);
        using (var deleted = await client.DeleteAsync("/demo", Cancel))
        {
            Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        }

        var second = await CreateAsync(client, alice, HttpStatusCode.Created);
        await AnalyzeAsync(second, new NoAi());

        Assert.Equal(first.LearningGoalId, second.LearningGoalId);
        Assert.Empty(first.Documents.Select(document => document.Id).Intersect(second.Documents.Select(document => document.Id)));
        Assert.All(second.Documents, document =>
            Assert.Equal(DocumentStatus.Ready, Query(db => db.Documents.IgnoreQueryFilters().Single(item => item.Id == document.Id)).Status));
    }

    // The learning goal stays, its own deletion is Planning's
    [Fact]
    public async Task Delete_TakesTheDemoDocuments_OthersStay()
    {
        var alice = NewUser();
        using var client = ClientFor(alice, testDouble: true);
        var demo = await CreateAsync(client, alice, HttpStatusCode.Created);
        using (var pasted = await client.PostAsJsonAsync("/documents", new { text = TestTexts.Lesson, confirmation = "material-1" }, Cancel))
        {
            Assert.Equal(HttpStatusCode.Created, pasted.StatusCode);
        }

        using var deleted = await client.DeleteAsync("/demo", Cancel);
        using var again = await client.DeleteAsync("/demo", Cancel);
        using var gone = await client.GetAsync("/demo", Cancel);

        Assert.Equal((HttpStatusCode.NoContent, HttpStatusCode.NotFound, HttpStatusCode.NotFound), (deleted.StatusCode, again.StatusCode, gone.StatusCode));
        Assert.Equal(DocumentOrigin.Material, Query(db => db.Documents.IgnoreQueryFilters().Single(document => document.OwnerId == alice)).Origin);
        foreach (var document in demo.Documents)
        {
            Assert.Single(await OutboxAsync<DocumentDeleted>(document.Id));
        }
    }

    // The demo answers know only whole pools: a short demo pool is never topped up. No quota, no call, no log line.
    [Fact]
    public async Task ShortDemoPool_IsNotToppedUp()
    {
        var alice = NewUser();
        using var client = ClientFor(alice, testDouble: true);
        var ai = new NoAi();
        var demo = await CreateAsync(client, alice, HttpStatusCode.Created);
        var topic = (await AnalyzeAsync(demo, ai))[0];
        await StoreAsync(db => db.QuestionPools.IgnoreQueryFilters().Where(pool => pool.TopicId == topic.Id)
            .ExecuteUpdateAsync(set => set.SetProperty(pool => pool.Questions, 5), Cancel));
        var topUps = ActivatorUtilities.CreateInstance<QuestionTopUps>(service.Services, (IChatClient)ai);
        var lines = service.Logs.Entries.Count;

        Assert.DoesNotContain(topic.Id, await topUps.WaitingAsync(Cancel));
        Assert.False(await topUps.TopUpAsync(topic.Id, Cancel));

        var pool = Query(db => db.QuestionPools.IgnoreQueryFilters().AsNoTracking().Single(item => item.TopicId == topic.Id));
        Assert.Equal((5, false, 0), (pool.Questions, pool.TopUpStopped, pool.TopUps));
        Assert.DoesNotContain(service.Logs.Entries.Skip(lines), entry => entry.Message.Contains(topic.Id.ToString(), StringComparison.Ordinal));
        Assert.Equal(0, ai.Calls);
        Assert.False(Query(db => db.GenerationCharges.IgnoreQueryFilters().Any(charge => charge.TopicId == topic.Id)));
    }

    // A demo document that brings sections to a topic with a pool adds nothing to it, asks nothing and gets ready (#915).
    [Fact]
    public async Task DemoMaterial_ForATopicWithAPool_AddsNothing_AndGetsReady()
    {
        var alice = NewUser();
        using var client = ClientFor(alice, testDouble: true);
        var ai = new NoAi();
        var demo = await CreateAsync(client, alice, HttpStatusCode.Created);
        var (first, second) = (demo.Documents[0].Id, demo.Documents[1].Id);
        var topic = (await AnalyzeAsync(demo with { Documents = [demo.Documents[0]] }, ai))[0];

        await ActivatorUtilities.CreateInstance<DocumentSplitter>(service.Services).SplitAsync(second, Cancel);
        await ActivatorUtilities.CreateInstance<DocumentAnalyzer>(service.Services, (IChatClient)ai).AnalyzeAsync(second, Cancel);
        var made = service.Knowledge.TakeOver(Assert.Single(await OutboxAsync<DocumentAnalyzed>(second)));
        service.Knowledge.Give(second, [topic with { SectionIds = [.. topic.SectionIds, .. made.SelectMany(item => item.SectionIds)] }]);
        Assert.True(await ActivatorUtilities.CreateInstance<QuestionPools>(service.Services, (IChatClient)ai).FinishAsync(second, Cancel));

        Assert.Equal(DocumentStatus.Ready, Query(db => db.Documents.IgnoreQueryFilters().Single(document => document.Id == second)).Status);
        Assert.Empty(await OutboxAsync<ItemsGenerated>(second));
        var secondSections = Query(db => db.Sections.IgnoreQueryFilters().Where(section => section.DocumentId == second).Select(section => section.Id).ToList());
        Assert.False(Query(db => db.PoolMaterials.IgnoreQueryFilters().Any(material => secondSections.Contains(material.SectionId))));
        Assert.Equal(0, ai.Calls);
        Assert.False(Query(db => db.AiAttempts.IgnoreQueryFilters().Any(attempt => attempt.DocumentId == first || attempt.DocumentId == second)));
    }

    private async Task StoreAsync(Func<ContentDbContext, Task> change)
    {
        using var scope = service.Services.CreateScope();
        await change(scope.ServiceProvider.GetRequiredService<ContentDbContext>());
    }

    // The worker's steps for each demo document: split, analyze, Knowledge takes the topics over, the pools follow.
    private async Task<List<KnowledgeTopic>> AnalyzeAsync(DemoDto demo, NoAi ai)
    {
        var topics = new List<KnowledgeTopic>();
        foreach (var document in demo.Documents)
        {
            await ActivatorUtilities.CreateInstance<DocumentSplitter>(service.Services).SplitAsync(document.Id, Cancel);
            await ActivatorUtilities.CreateInstance<DocumentAnalyzer>(service.Services, (IChatClient)ai).AnalyzeAsync(document.Id, Cancel);
            topics.AddRange(service.Knowledge.TakeOver(Assert.Single(await OutboxAsync<DocumentAnalyzed>(document.Id))));
            Assert.True(await ActivatorUtilities.CreateInstance<QuestionPools>(service.Services, (IChatClient)ai).FinishAsync(document.Id, Cancel));
        }

        return topics;
    }

    private List<Guid> DocumentsOf(string user) =>
        Query(db => db.Documents.IgnoreQueryFilters().Where(document => document.OwnerId == user).Select(document => document.Id).ToList());

    private async Task PauseAsync(bool paused)
    {
        using var scope = service.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IAiSwitch>().SetAsync(paused, Cancel);
    }

    private async Task<DemoDto> CreateAsync(HttpClient client, string user, HttpStatusCode status, Guid? goal = null)
    {
        using var response = await client.PostAsJsonAsync("/demo", new { learningGoalId = goal ?? service.Planning.GoalOf(user) }, Cancel);
        Assert.Equal(status, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<DemoDto>(Cancel))!;
    }

    private async Task<List<T>> OutboxAsync<T>(Guid documentId)
    {
        using var scope = service.Services.CreateScope();
        var subject = EventRoute.For(typeof(T)).Subject;
        var payloads = await scope.ServiceProvider.GetRequiredService<ContentDbContext>().Set<OutboxMessage>()
            .Where(message => message.Subject == subject && message.Payload.Contains(documentId.ToString()))
            .Select(message => message.Payload)
            .ToListAsync(Cancel);
        return [.. payloads.Select(payload => JsonSerializer.Deserialize<T>(payload, JsonSerializerOptions.Web)!)];
    }

    private T Query<T>(Func<ContentDbContext, T> query)
    {
        using var scope = service.Services.CreateScope();
        return query(scope.ServiceProvider.GetRequiredService<ContentDbContext>());
    }

    private HttpClient ClientFor(string userId, bool testDouble)
    {
        var client = service.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            testDouble ? TestTokens.Create(userId, claims: [new Claim("test_double", "true", ClaimValueTypes.Boolean)]) : TestTokens.Create(userId));
        return client;
    }

    private static string NewUser() => $"alice-{Guid.NewGuid():N}";

    private sealed record DemoDto(Guid LearningGoalId, DocumentDto[] Documents, MaterialDto Material);

    private sealed record MaterialDto(string Author, string License);

    private sealed record DocumentDto(Guid Id, string Title, string Status, string Origin);

    // The configured AI of the worker. The demo must never get here.
    private sealed class NoAi : IChatClient
    {
        public int Calls { get; private set; }

        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            Calls++;
            throw new InvalidOperationException("The demo asked the AI.");
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }
}