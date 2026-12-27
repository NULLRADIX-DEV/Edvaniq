using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

using Edvaniq.BuildingBlocks.Messaging;
using Edvaniq.Services.Knowledge.Contracts;
using Edvaniq.Services.Planning.Domain;
using Edvaniq.Services.Planning.Infrastructure;
using Edvaniq.Testing;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Services.Planning.IntegrationTests;

// #524: today and tomorrow stay as shown, the change lands on the days after
public sealed class KeptPlanTests(ServiceFactory service) : IClassFixture<ServiceFactory>
{
    private const string Consumer = $"{InfrastructureExtensions.ServiceKey}-TopicsChangedHandler";

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static DateOnly Today => SharedKernel.StudyDay.Of(DateTime.UtcNow);

    [Theory]
    [InlineData("exam")]
    [InlineData("topic")]
    [InlineData("mastery")]
    public async Task Change_LeavesTodayAndTomorrow_AndMovesTheRest(string change)
    {
        var user = await UserAsync();
        await FinishFirstBlockAsync(user);
        var before = await WeekAsync(user);

        switch (change)
        {
            case "exam":
                Query(db => db.LearningGoals.IgnoreQueryFilters().Where(goal => goal.Id == user.Goal)
                    .ExecuteUpdate(goal => goal.SetProperty(entry => entry.ExamDate, Today.AddDays(4))));
                break;
            case "topic":
                AddTopic(user, "new", 50);
                break;
            default:
                service.LearningEngine.Set(user.Token, user.Topics[2], 5, "weakness");
                break;
        }

        var after = await WeekAsync(user);

        Assert.Equal(Texts(before.Take(2)), Texts(after.Take(2)));
        Assert.NotEqual(Texts(before.Skip(2)), Texts(after.Skip(2)));
        Assert.Contains(after[0].Blocks, block => block.Done);
    }

    [Fact]
    public async Task DoneBlock_KeepsTheReasonItWasPlannedFor()
    {
        var user = await UserAsync();
        var first = (await WeekAsync(user))[0].Blocks[0];
        Assert.NotNull(first.Reason);
        await FinishFirstBlockAsync(user);

        var done = (await WeekAsync(user))[0].Blocks.Single(block => block.Id == first.Id);

        Assert.Equal(first with { Done = true }, done);
    }

    // #526: the same stored plan, only one of them learned yesterday
    [Theory]
    [InlineData(null, true)]
    [InlineData(SessionOutcome.Aborted, false)]
    [InlineData(SessionOutcome.Completed, false)]
    public async Task MissedYesterday_PlansTodayOnceMore(SessionOutcome? session, bool replanned)
    {
        var user = await UserAsync();
        await WeekAsync(user);
        var shown = LookedInYesterday(user, session);

        service.LearningEngine.Set(user.Token, user.Topics[0], 95, "secure");
        service.LearningEngine.Set(user.Token, user.Topics[2], 5, "weakness");
        var weeks = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => WeekAsync(user)));

        Assert.All(weeks, week => Assert.Equal(Texts(weeks[0]), Texts(week)));
        Assert.Equal(!replanned, shown.SequenceEqual(weeks[0][0].Blocks.Select(block => block.Id)));
        Assert.All(weeks[0], day => Assert.InRange(day.Blocks.Sum(block => block.Minutes), 0, 30));

        service.LearningEngine.Set(user.Token, user.Topics[0], 10, "weakness");
        Assert.Equal(Texts(weeks[0].Take(2)), Texts((await WeekAsync(user)).Take(2)));
    }

    [Fact]
    public async Task RequestsAtOnce_ShowTheSamePlan_AndStoreItOnce()
    {
        var user = await UserAsync();

        var weeks = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => WeekAsync(user)));

        Assert.All(weeks, week => Assert.Equal(Texts(weeks[0]), Texts(week)));
        Assert.Equal(weeks[0].Take(2).Sum(day => day.Blocks.Count), BlocksOf(user.Name).Count);
        Assert.Equal(1, Query(db => db.PlanMemories.IgnoreQueryFilters().Count(memory => memory.OwnerId == user.Name)));
    }

    [Fact]
    public async Task RequestsAtOnce_AfterAChange_NeverFail()
    {
        var user = await UserAsync();
        await WeekAsync(user);

        for (var round = 0; round < 5; round++)
        {
            service.LearningEngine.Set(user.Token, user.Topics[round % 3], 5 + (round * 15), "building");
            await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => WeekAsync(user)));
        }

        var week = await WeekAsync(user);
        Assert.Equal(
            week.Take(2).SelectMany(day => day.Blocks).Select(block => block.Id).Order(),
            BlocksOf(user.Name).Select(block => block.Id).Order());
    }

    [Fact]
    public async Task DeletedGoal_TakesItsStoredPlanAlong_OthersKeepTheirs()
    {
        var (alice, bob) = (await UserAsync(), await UserAsync());
        await WeekAsync(alice);
        await WeekAsync(bob);
        var ofBob = BlocksOf(bob.Name).Count;
        Assert.NotEmpty(BlocksOf(alice.Name));

        using var client = ClientFor(alice);
        using var deleted = await client.DeleteAsync($"/learning-goals/{alice.Goal}", Cancel);

        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Empty(BlocksOf(alice.Name));
        Assert.DoesNotContain(
            Query(db => db.PlanMemories.IgnoreQueryFilters().AsNoTracking().Where(memory => memory.OwnerId == alice.Name).ToList()),
            memory => memory.Goals.Any(goal => goal.LearningGoalId == alice.Goal));
        Assert.Equal(ofBob, BlocksOf(bob.Name).Count);
    }

    [Fact]
    public async Task GoalDeletedWhileOthersRead_LeavesNoBlock_AndNoRequestFails()
    {
        for (var round = 0; round < 5; round++)
        {
            var user = await UserAsync();
            await WeekAsync(user);

            // so the requests have something to store
            service.LearningEngine.Set(user.Token, user.Topics[0], 90, "secure");
            using var client = ClientFor(user);
            var reads = Enumerable.Range(0, 6).Select(_ => WeekAsync(user)).ToList();
            var deletion = client.DeleteAsync($"/learning-goals/{user.Goal}", Cancel);
            reads.AddRange(Enumerable.Range(0, 3).Select(_ => WeekAsync(user)));

            using var deleted = await deletion;
            await Task.WhenAll(reads);

            Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
            Assert.Empty(BlocksOf(user.Name));
            Assert.All(await WeekAsync(user), day => Assert.Empty(day.Blocks));
        }
    }

    [Fact]
    public async Task RemovedTopic_TakesItsStoredBlocksAlong()
    {
        var user = await UserAsync();
        await WeekAsync(user);
        var gone = BlocksOf(user.Name)[0].TopicId;

        await KeepTopicsAsync(user, [.. user.Topics.Where(topic => topic != gone)]);

        Assert.DoesNotContain(BlocksOf(user.Name), block => block.TopicId == gone);
        Assert.All(await WeekAsync(user), day => Assert.DoesNotContain(day.Blocks, block => block.TopicId == gone));
    }

    // or the first new topic alone fills today and tomorrow
    [Fact]
    public async Task GoalWithAllItsTopicsReplaced_StartsOver()
    {
        var user = await UserAsync();
        await FinishFirstBlockAsync(user);
        await KeepTopicsAsync(user, []);

        AddTopic(user, "building", 50);
        await WeekAsync(user);
        AddTopic(user, "weakness", 20);

        Assert.Contains(user.Topics[^1], (await WeekAsync(user))[0].Blocks.Select(block => block.TopicId));
    }

    private async Task KeepTopicsAsync(User user, List<Guid> topics)
    {
        var id = Guid.NewGuid();
        var state = new TopicsChanged(user.Name, user.Goal, DateTime.UtcNow, topics, []);
        await service.Services.GetRequiredService<InMemoryTransport>().PublishAsync(
            new OutgoingMessage(EventRoute.For(typeof(TopicsChanged)).Subject, id, JsonSerializer.Serialize(state, JsonSerializerOptions.Web), null), Cancel);
        var deadline = DateTime.UtcNow + Timeout;
        while (Query(db => db.Set<InboxMessage>().Count(entry => entry.MessageId == id && entry.Consumer == Consumer)) == 0)
        {
            Assert.True(DateTime.UtcNow < deadline, "The state was not handled.");
            await Task.Delay(100, Cancel);
        }
    }

    private async Task<User> UserAsync()
    {
        var name = $"alice-{Guid.NewGuid():N}";
        var user = new User(name, TestTokens.Create(name), Guid.NewGuid(), []);
        await using (var scope = service.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PlanningDbContext>();
            db.LearningGoals.Add(LearningGoal.Create(
                user.Goal,
                name,
                new LearningGoalFields(LearningGoalKind.ExamPreparation, "Bio", null, Today.AddDays(14), null, LearningGoalFields.DefaultOutputLanguage, null),
                DateTime.UtcNow));
            await db.SaveChangesAsync(Cancel);
        }

        AddTopic(user, "weakness", 20);
        AddTopic(user, "building", 50);
        AddTopic(user, "building", 70);
        return user;
    }

    private void AddTopic(User user, string state, int mastery)
    {
        var topic = Guid.NewGuid();
        Query(db =>
        {
            db.KnownTopics.Add(KnownTopic.Create(user.Name, topic, user.Goal, hidden: false));
            return db.SaveChanges();
        });
        service.Assessment.Set(user.Token, topic);
        service.LearningEngine.Set(user.Token, topic, mastery, state);
        user.Topics.Add(topic);
    }

    // stores what a look at the plan yesterday would have left, answers the blocks it had for today
    private List<Guid> LookedInYesterday(User user, SessionOutcome? session)
    {
        KeptDay DayOf(DateOnly day, params (int Topic, BlockKind Kind, int Minutes)[] blocks) =>
            new(day, 0, [.. blocks.Select(block => new KeptBlock(
                DayBlocks.IdFor(user.Name, user.Goal, day, user.Topics[block.Topic], block.Kind, 0),
                user.Goal,
                new Domain.Block(user.Topics[block.Topic], block.Minutes, block.Kind),
                BlockReasonKind.Weakness))]);
        var yesterday = DayOf(Today.AddDays(-1), (0, BlockKind.Learn, 15), (1, BlockKind.Learn, 15));
        var today = DayOf(Today, (0, BlockKind.Review, 5), (0, BlockKind.Learn, 15), (1, BlockKind.Learn, 10));

        Query(db =>
        {
            db.PlannedBlocks.IgnoreQueryFilters().Where(block => block.OwnerId == user.Name).ExecuteDelete();
            var memory = db.PlanMemories.IgnoreQueryFilters().AsTracking().Single(entry => entry.OwnerId == user.Name);
            memory.Update(new KeptPlan(memory.Version, [new KeptGoal(user.Goal, Today.AddDays(-5))], [yesterday, today]));
            foreach (var day in new[] { yesterday, today })
            {
                db.PlannedBlocks.AddRange(day.Blocks.Select((block, position) => PlannedBlock.Create(user.Name, day.StudyDay, block, position)));
            }

            if (session is { } outcome)
            {
                db.Sessions.Add(SessionOf(user, yesterday, outcome));
            }

            return db.SaveChanges();
        });
        return [.. today.Blocks.Select(block => block.Id)];
    }

    private static Session SessionOf(User user, KeptDay day, SessionOutcome outcome)
    {
        var block = day.Blocks[0];
        var started = day.StudyDay.ToDateTime(new TimeOnly(12, 0), DateTimeKind.Utc);
        var session = Session.Start(Guid.NewGuid(), user.Name, user.Goal, day.StudyDay, new DayBlock(block.Id, user.Goal, block.Block, Done: false), started);
        Assert.True(outcome == SessionOutcome.Aborted ? session.Abort(started.AddMinutes(5)) : session.Complete(started.AddMinutes(5)));
        return session;
    }

    private async Task FinishFirstBlockAsync(User user)
    {
        var block = (await WeekAsync(user))[0].Blocks[0];
        using var client = ClientFor(user);
        using var started = await client.PostAsJsonAsync("/sessions", new { blockId = block.Id }, Cancel);
        Assert.Equal(HttpStatusCode.Created, started.StatusCode);
        var session = (await started.Content.ReadFromJsonAsync<Started>(Cancel))!.Id;
        using var completed = await client.PostAsJsonAsync($"/sessions/{session}/complete", new { }, Cancel);
        Assert.Equal(HttpStatusCode.OK, completed.StatusCode);
    }

    private async Task<List<Day>> WeekAsync(User user)
    {
        using var client = ClientFor(user);
        using var response = await client.GetAsync("/plan/week", Cancel);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<Week>(Cancel))!.Days;
    }

    private HttpClient ClientFor(User user)
    {
        var client = service.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", user.Token);
        return client;
    }

    private static List<string> Texts(IEnumerable<Day> days) => [.. days.Select(day => $"{day.StudyDay:O} {string.Join(", ", day.Blocks.Select(block => block with { Reason = null }))}")];

    private List<PlannedBlock> BlocksOf(string user) =>
        Query(db => db.PlannedBlocks.IgnoreQueryFilters().AsNoTracking().Where(block => block.OwnerId == user).ToList());

    private T Query<T>(Func<PlanningDbContext, T> query)
    {
        using var scope = service.Services.CreateScope();
        return query(scope.ServiceProvider.GetRequiredService<PlanningDbContext>());
    }

    private sealed record User(string Name, string Token, Guid Goal, List<Guid> Topics);

    private sealed record Week(List<Day> Days);

    private sealed record Day(DateOnly StudyDay, List<Block> Blocks);

    private sealed record Block(Guid Id, Guid TopicId, string Kind, int Minutes, bool Done, Reason? Reason);

    private sealed record Reason(string Kind, int? DaysToExam);

    private sealed record Started(Guid Id);
}