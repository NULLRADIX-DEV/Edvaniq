using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

using Edvaniq.BuildingBlocks.Contracts;
using Edvaniq.BuildingBlocks.Messaging;
using Edvaniq.Services.Knowledge.Contracts;
using Edvaniq.Services.Planning.Application;
using Edvaniq.Services.Planning.Contracts;
using Edvaniq.Services.Planning.Domain;
using Edvaniq.Services.Planning.Infrastructure;
using Edvaniq.Testing;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Services.Planning.IntegrationTests;

// #539: a deleted learning goal takes everything Planning has on it along, and nothing else
public sealed class LearningGoalDeletionTests(ServiceFactory service) : IClassFixture<ServiceFactory>
{
    private const string Consumer = $"{InfrastructureExtensions.ServiceKey}-TopicsChangedHandler";

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private static readonly DateTime First = new(2026, 12, 1, 9, 0, 0, DateTimeKind.Utc);

    // The stubs know a user by the exact token, a new one differs every second
    private readonly Dictionary<string, string> tokens = [];

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task DeletedGoal_TakesAllItsRowsAlong_OtherGoalsAndUsersKeepTheirs()
    {
        var (alice, client) = NewUser("alice");
        var (bob, bobClient) = NewUser("bob");
        var (deleted, kept, bobs) = (await CreateAsync(client, "Mathe"), await CreateAsync(client, "Bio"), await CreateAsync(bobClient, "Mathe"));
        foreach (var (user, goal) in new[] { (alice, deleted), (alice, kept), (bob, bobs) })
        {
            Seed(user, goal);
        }

        Assert.DoesNotContain(0, RowsOf(deleted).Values);
        var before = (RowsOf(kept), RowsOf(bobs));
        int ReviewsOf(string user) => Query(db => db.Reviews.IgnoreQueryFilters().Count(review => review.OwnerId == user));
        Assert.Equal((2, 1), (ReviewsOf(alice), ReviewsOf(bob)));

        Assert.Equal(HttpStatusCode.NoContent, await DeleteAsync(client, deleted, "?deleteOwnCards=true"));

        Assert.All(RowsOf(deleted), table => Assert.Equal(0, table.Value));
        Assert.Equal(before.Item1, RowsOf(kept));
        Assert.Equal(before.Item2, RowsOf(bobs));
        Assert.Equal((1, 1), (ReviewsOf(alice), ReviewsOf(bob)));
        var marker = Assert.Single(MarkersOf(alice));
        Assert.Equal((deleted, true), (marker.LearningGoalId, marker.DeleteOwnCards));
        Assert.Empty(MarkersOf(bob));
    }

    [Fact]
    public async Task DeletedGoal_IsGoneFromListPlanAndWeekAtOnce()
    {
        var (alice, client) = NewUser("alice");
        var (deleted, kept) = (await CreateAsync(client, "Mathe"), await CreateAsync(client, "Bio"));
        AddTopic(alice, deleted);
        AddTopic(alice, kept);
        Assert.Contains(deleted, (await PlanAsync(client)).Blocks.Select(block => block.LearningGoalId));

        await DeleteAsync(client, deleted);

        Assert.Equal([kept], (await client.GetFromJsonAsync<List<Goal>>("/learning-goals", Cancel))!.Select(goal => goal.Id));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(client, $"/learning-goals/{deleted}"));
        var today = await PlanAsync(client);
        var week = (await client.GetFromJsonAsync<Week>("/plan/week", Cancel))!;
        Assert.Equal(30, today.Blocks.Sum(block => block.Minutes));
        Assert.All(today.Blocks.Concat(week.Days.SelectMany(day => day.Blocks)), block => Assert.Equal(kept, block.LearningGoalId));
    }

    // #522: before the exam, after it and once the goal is completed
    [Theory]
    [InlineData("active")]
    [InlineData("needsDecision")]
    [InlineData("completed")]
    public async Task Goal_CanBeDeleted_InEveryStatus(string status)
    {
        var (alice, client) = NewUser("alice");
        var exam = SharedKernel.StudyDay.Of(DateTime.UtcNow).AddDays(status == "active" ? 5 : -1);
        var goal = LearningGoal.Create(
            Guid.NewGuid(),
            alice,
            new LearningGoalFields(LearningGoalKind.ExamPreparation, "Mathe", null, exam, null, LearningGoalFields.DefaultOutputLanguage, null),
            DateTime.UtcNow);
        Save(db => db.LearningGoals.Add(goal));
        if (status == "completed")
        {
            using var completed = await client.PutAsync($"/learning-goals/{goal.Id}/completed", null, Cancel);
            Assert.Equal(HttpStatusCode.OK, completed.StatusCode);
        }

        using var before = JsonDocument.Parse(await client.GetStringAsync($"/learning-goals/{goal.Id}", Cancel));
        Assert.Equal(status, before.RootElement.GetProperty("status").GetString());

        Assert.Equal(HttpStatusCode.NoContent, await DeleteAsync(client, goal.Id));

        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(client, $"/learning-goals/{goal.Id}"));
        Assert.Empty((await client.GetFromJsonAsync<List<Goal>>("/learning-goals", Cancel))!);
        Assert.Equal(goal.Id, Assert.Single(MarkersOf(alice)).LearningGoalId);
    }

    [Fact]
    public async Task LastGoal_LeavesAnEmptyPlanWithItsReason()
    {
        var (alice, client) = NewUser("alice");
        var goal = await CreateAsync(client, "Mathe");
        AddTopic(alice, goal);

        await DeleteAsync(client, goal);

        var today = await PlanAsync(client);
        Assert.Equal((0, "noTopics"), (today.Blocks.Count, today.EmptyReason));
        Assert.Equal("noTopics", (await client.GetFromJsonAsync<Week>("/plan/week", Cancel))!.EmptyReason);
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(client, "/daily-budget"));
    }

    [Fact]
    public async Task RunningSession_EndsWithTheGoal_AndTheNextOneCanStart()
    {
        var (alice, client) = NewUser("alice");
        var (deleted, kept) = (await CreateAsync(client, "Mathe"), await CreateAsync(client, "Bio"));
        AddTopic(alice, deleted);
        AddTopic(alice, kept);
        var running = await StartAsync(client, deleted);

        await DeleteAsync(client, deleted);

        var sent = Assert.Single(EventsOf(running));
        Assert.Equal((alice, false), (sent.UserId, sent.Completed));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(client, $"/sessions/{running}"));
        Assert.Equal(HttpStatusCode.NoContent, await StatusAsync(client, "/sessions/active"));
        using var late = await client.PostAsync($"/sessions/{running}/complete", null, Cancel);
        Assert.Equal(HttpStatusCode.NotFound, late.StatusCode);
        await StartAsync(client, kept);
    }

    [Fact]
    public async Task SessionOnAnotherGoal_GoesOn()
    {
        var (alice, client) = NewUser("alice");
        var (deleted, kept) = (await CreateAsync(client, "Mathe"), await CreateAsync(client, "Bio"));
        AddTopic(alice, kept);
        var running = await StartAsync(client, kept);

        await DeleteAsync(client, deleted);

        Assert.Empty(EventsOf(running));
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(client, "/sessions/active"));
    }

    [Fact]
    public async Task SignalsWhileDeleting_NeverBringTheGoalBack()
    {
        for (var round = 0; round < 5; round++)
        {
            var (alice, client) = NewUser("alice");
            var goal = await CreateAsync(client, "Mathe");
            AddTopic(alice, goal);
            var running = await StartAsync(client, goal);

            var deleting = DeleteAsync(client, goal);
            var signals = await Task.WhenAll(new[] { "activity", "complete", "abort" }.Select(async signal =>
            {
                using var response = await client.PostAsync($"/sessions/{running}/{signal}", null, Cancel);
                return response.StatusCode;
            }));

            Assert.Equal(HttpStatusCode.NoContent, await deleting);
            Assert.All(signals, status => Assert.True(status < HttpStatusCode.InternalServerError, $"{status}"));
            Assert.All(RowsOf(goal), table => Assert.Equal(0, table.Value));
            Assert.Single(EventsOf(running));
        }
    }

    [Fact]
    public async Task StartWhileDeleting_LeavesNoSession()
    {
        for (var round = 0; round < 5; round++)
        {
            var (alice, client) = NewUser("alice");
            var goal = await CreateAsync(client, "Mathe");
            AddTopic(alice, goal);
            var block = (await PlanAsync(client)).Blocks[0].Id;

            var deleting = DeleteAsync(client, goal);
            using var start = await client.PostAsJsonAsync("/sessions", new { blockId = block }, Cancel);

            Assert.Equal(HttpStatusCode.NoContent, await deleting);
            Assert.True(start.StatusCode is HttpStatusCode.Created or HttpStatusCode.NotFound, $"{start.StatusCode}");
            Assert.All(RowsOf(goal), table => Assert.Equal(0, table.Value));
        }
    }

    [Fact]
    public async Task SecondDeletion_IsNoError_AndKeepsTheFirstChoice()
    {
        var (alice, client) = NewUser("alice");
        var goal = await CreateAsync(client, "Mathe");

        Assert.Equal(HttpStatusCode.NoContent, await DeleteAsync(client, goal));
        var first = Assert.Single(MarkersOf(alice));
        Assert.Equal(HttpStatusCode.NoContent, await DeleteAsync(client, goal, "?deleteOwnCards=true"));

        var second = Assert.Single(MarkersOf(alice));
        Assert.Equal((first.DeletedAt, false), (second.DeletedAt, second.DeleteOwnCards));
    }

    [Fact]
    public async Task TwoDeletionsAtOnce_BothSucceed()
    {
        for (var round = 0; round < 5; round++)
        {
            var (alice, client) = NewUser("alice");
            var goal = await CreateAsync(client, "Mathe");

            var answers = await Task.WhenAll(DeleteAsync(client, goal, "?deleteOwnCards=true"), DeleteAsync(client, goal, "?deleteOwnCards=false"));

            Assert.All(answers, answer => Assert.Equal(HttpStatusCode.NoContent, answer));
            Assert.Single(MarkersOf(alice));
            Assert.Equal(1, CountOf(alice));
        }
    }

    [Fact]
    public async Task UnknownForeignAndUntakenDefaultGoals_AreNotFound()
    {
        var (alice, client) = NewUser("alice");
        var (bob, bobClient) = NewUser("bob");
        var foreign = await CreateAsync(bobClient, "Mathe");
        var untaken = await DefaultAsync(client);

        foreach (var goal in new[] { Guid.NewGuid(), foreign, untaken })
        {
            Assert.Equal(HttpStatusCode.NotFound, await DeleteAsync(client, goal));
        }

        Assert.Empty(MarkersOf(alice).Concat(MarkersOf(bob)));
        Assert.Equal(untaken, await DefaultAsync(client));
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(bobClient, $"/learning-goals/{foreign}"));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(1)]
    public async Task LateState_BringsNoTopicBack_AndClearsWhatIsLeft(int seconds)
    {
        var (alice, client) = NewUser("alice");
        var goal = await CreateAsync(client, "Mathe");
        await DeliverAsync(new TopicsChanged(alice, goal, First, [Guid.NewGuid()], []));
        await DeleteAsync(client, goal);
        var left = Guid.NewGuid();
        Save(db => db.KnownTopics.Add(KnownTopic.Create(alice, left, goal, hidden: false)));

        await DeliverAsync(new TopicsChanged(alice, goal, First.AddSeconds(seconds), [left, Guid.NewGuid()], []));

        Assert.All(RowsOf(goal), table => Assert.Equal(0, table.Value));
    }

    [Fact]
    public async Task NextGoalAfterTheDefaultOne_GetsANewId()
    {
        var (alice, client) = NewUser("alice");
        for (var deletions = 0; deletions < 3; deletions++)
        {
            Assert.Equal(LearningGoal.DefaultIdFor(alice, deletions), await DefaultAsync(client));
            var goal = await CreateAsync(client, "Mathe");
            Assert.Equal(LearningGoal.DefaultIdFor(alice, deletions), goal);
            Assert.True(Assert.Single((await client.GetFromJsonAsync<List<Goal>>("/learning-goals", Cancel))!).InPlan);
            Assert.Equal(HttpStatusCode.NoContent, await DeleteAsync(client, goal));
        }

        Assert.Equal(3, MarkersOf(alice).Count);
    }

    [Fact]
    public async Task DeletingAnotherGoal_KeepsTheDefaultId()
    {
        var (alice, client) = NewUser("alice");
        var first = await CreateAsync(client, "Mathe");
        var second = await CreateAsync(client, "Bio");

        await DeleteAsync(client, second);

        Assert.Equal(first, await DefaultAsync(client));
        Assert.Equal(0, CountOf(alice));
    }

    [Fact]
    public async Task DefaultGoalAskedForWhileDeleting_NeverHasADeletedId()
    {
        for (var round = 0; round < 5; round++)
        {
            var (alice, client) = NewUser("alice");
            var goal = await CreateAsync(client, "Mathe");

            var deleting = DeleteAsync(client, goal);
            await Task.WhenAll(DefaultAsync(client), DefaultAsync(client), CreateAsync(client, "Bio"));

            Assert.Equal(HttpStatusCode.NoContent, await deleting);
            var stored = Query(db => db.LearningGoals.IgnoreQueryFilters().Where(item => item.OwnerId == alice).Select(item => item.Id).ToList());
            Assert.DoesNotContain(goal, stored);
            Assert.Equal(LearningGoal.DefaultIdFor(alice, 1), await DefaultAsync(client));
        }
    }

    // #546: after a restore the goals may be back, and the count is as old as the backup
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RepeatedDeletions_WorkWithoutAUser_InAnyOrder(bool restored)
    {
        var (alice, client) = NewUser("alice");
        if (restored)
        {
            Seed(alice, await CreateAsync(client, "Mathe"));
        }

        var (first, second) = (LearningGoal.DefaultIdFor(alice), LearningGoal.DefaultIdFor(alice, 1));
        foreach (var (goal, deletedAt, cards) in new[] { (second, First.AddDays(1), false), (first, First, true), (first, First.AddDays(2), false) })
        {
            using var scope = service.Services.CreateScope();
            await scope.ServiceProvider.GetRequiredService<ILearningGoalDeletion>().RepeatAsync(alice, goal, deletedAt, cards, Cancel);
        }

        Assert.All(RowsOf(first), table => Assert.Equal(0, table.Value));
        Assert.Equal([(first, First, true), (second, First.AddDays(1), false)], MarkersOf(alice).Select(goal => (goal.LearningGoalId, goal.DeletedAt, goal.DeleteOwnCards)));
        Assert.Equal(LearningGoal.DefaultIdFor(alice, 2), await CreateAsync(client, "Bio"));
    }

    private (string User, HttpClient Client) NewUser(string name)
    {
        var user = $"{name}-{Guid.NewGuid():N}";
        var client = service.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokens[user] = TestTokens.Create(user));
        return (user, client);
    }

    private static async Task<Guid> CreateAsync(HttpClient client, string name)
    {
        using var response = await client.PostAsJsonAsync("/learning-goals", new { kind = "FreeLearning", name }, Cancel);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<Goal>(Cancel))!.Id;
    }

    private static async Task<Guid> DefaultAsync(HttpClient client)
    {
        using var response = await client.PostAsync("/learning-goals/default", null, Cancel);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<Goal>(Cancel))!.Id;
    }

    private static async Task<HttpStatusCode> DeleteAsync(HttpClient client, Guid goal, string query = "")
    {
        using var response = await client.DeleteAsync($"/learning-goals/{goal}{query}", Cancel);
        return response.StatusCode;
    }

    private static async Task<HttpStatusCode> StatusAsync(HttpClient client, string path)
    {
        using var response = await client.GetAsync(path, Cancel);
        return response.StatusCode;
    }

    private static async Task<Plan> PlanAsync(HttpClient client) => (await client.GetFromJsonAsync<Plan>("/plan/today", Cancel))!;

    private static async Task<Guid> StartAsync(HttpClient client, Guid goal)
    {
        var block = (await PlanAsync(client)).Blocks.First(entry => entry.LearningGoalId == goal);
        using var response = await client.PostAsJsonAsync("/sessions", new { blockId = block.Id }, Cancel);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<Started>(Cancel))!.Id;
    }

    // A row in every table that names the goal.
    private void Seed(string user, Guid goal) => Save(db =>
    {
        var today = SharedKernel.StudyDay.Of(DateTime.UtcNow);
        var block = new Block(Guid.NewGuid(), 15);
        db.KnownTopics.Add(KnownTopic.Create(user, block.TopicId, goal, hidden: false));
        db.TopicsSnapshots.Add(TopicsSnapshot.Create(user, goal, First));
        db.DoneBlocks.Add(DoneBlock.Create(Guid.NewGuid(), user, goal, today, block, DateTime.UtcNow));
        var session = Session.Start(Guid.NewGuid(), user, goal, today, new DayBlock(Guid.NewGuid(), goal, block, Done: false), DateTime.UtcNow);
        session.Attach(Review.Create(session.Id, user, 10, new ReviewContent(1, [block.TopicId], [Guid.NewGuid()], [new(block.TopicId, 2)]), ReviewSources.None));
        session.Abort(DateTime.UtcNow);
        db.Sessions.Add(session);
    });

    private void AddTopic(string user, Guid goal)
    {
        var topic = Guid.NewGuid();
        Save(db => db.KnownTopics.Add(KnownTopic.Create(user, topic, goal, hidden: false)));
        var token = tokens[user];
        service.Assessment.Set(token, topic);
        service.LearningEngine.Set(token, topic, 20);
    }

    private Dictionary<string, int> RowsOf(Guid goal) => Query(db => new Dictionary<string, int>
    {
        ["LearningGoals"] = db.LearningGoals.IgnoreQueryFilters().Count(item => item.Id == goal),
        ["KnownTopics"] = db.KnownTopics.IgnoreQueryFilters().Count(item => item.LearningGoalId == goal),
        ["TopicsSnapshots"] = db.TopicsSnapshots.IgnoreQueryFilters().Count(item => item.LearningGoalId == goal),
        ["DoneBlocks"] = db.DoneBlocks.IgnoreQueryFilters().Count(item => item.LearningGoalId == goal),
        ["Sessions"] = db.Sessions.IgnoreQueryFilters().Count(item => item.LearningGoalId == goal),
    });

    private List<DeletedLearningGoal> MarkersOf(string user) =>
        Query(db => db.DeletedLearningGoals.IgnoreQueryFilters().AsNoTracking().Where(goal => goal.OwnerId == user).OrderBy(goal => goal.DeletedAt).ToList());

    private int CountOf(string user) =>
        Query(db => db.DefaultGoalDeletions.IgnoreQueryFilters().Where(item => item.OwnerId == user).Select(item => item.Count).FirstOrDefault());

    private List<SessionCompleted> EventsOf(Guid session) =>
        [.. Query(db => db.Set<OutboxMessage>().AsNoTracking()
                .Where(message => message.Subject == $"{InfrastructureExtensions.ServiceKey}.sessioncompleted")
                .ToList())
            .Select(message => JsonSerializer.Deserialize<SessionCompleted>(message.Payload, JsonSerializerOptions.Web)!)
            .Where(sent => sent.SessionId == session)];

    private async Task DeliverAsync(TopicsChanged changed)
    {
        var id = Guid.NewGuid();
        await service.Services.GetRequiredService<InMemoryTransport>().PublishAsync(
            new OutgoingMessage(EventRoute.For(typeof(TopicsChanged)).Subject, id, JsonSerializer.Serialize(changed, JsonSerializerOptions.Web), null), Cancel);
        var deadline = DateTime.UtcNow + Timeout;
        while (Query(db => db.Set<InboxMessage>().Count(entry => entry.MessageId == id && entry.Consumer == Consumer)) == 0)
        {
            Assert.True(DateTime.UtcNow < deadline, "The state was not handled.");
            await Task.Delay(100, Cancel);
        }
    }

    private T Query<T>(Func<PlanningDbContext, T> query)
    {
        using var scope = service.Services.CreateScope();
        return query(scope.ServiceProvider.GetRequiredService<PlanningDbContext>());
    }

    private void Save(Action<PlanningDbContext> change)
    {
        using var scope = service.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PlanningDbContext>();
        change(db);
        db.SaveChanges();
    }

    private sealed record Goal(Guid Id, bool InPlan);

    private sealed record Plan(List<PlannedBlock> Blocks, string? EmptyReason);

    private sealed record Week(List<Day> Days, string? EmptyReason);

    private sealed record Day(List<PlannedBlock> Blocks);

    private sealed record PlannedBlock(Guid Id, int Minutes, Guid LearningGoalId);

    private sealed record Started(Guid Id);
}