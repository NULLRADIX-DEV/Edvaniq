using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;

using Edvaniq.Services.Planning.Domain;
using Edvaniq.Services.Planning.Infrastructure;
using Edvaniq.Testing;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Edvaniq.Services.Planning.IntegrationTests;

// #1281: ended sessions and done blocks go after 12 months
public sealed class SessionRetentionTests(ServiceFactory service) : IClassFixture<ServiceFactory>
{
    private static readonly TimeSpan Margin = TimeSpan.FromMinutes(5);

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static DateTime Cutoff => DateTime.UtcNow.AddMonths(-SessionRetention.Months);

    [Fact]
    public void OnlyRowsPastTwelveMonths_Go_ForEveryUser()
    {
        var (alice, bob) = (NewUser().User, NewUser().User);
        var (aliceGoal, bobGoal) = (AddGoal(alice), AddGoal(bob));
        AddEnded(alice, aliceGoal, Cutoff - Margin);
        AddEnded(bob, bobGoal, Cutoff - Margin, abort: true);
        AddDone(alice, aliceGoal, Cutoff - Margin);
        AddDone(bob, bobGoal, Cutoff - Margin);
        var young = AddEnded(alice, aliceGoal, Cutoff + Margin);
        var youngBlock = AddDone(alice, aliceGoal, Cutoff + Margin);

        Run();

        Assert.Equal([young], SessionsOf(alice));
        Assert.Equal([young], ReviewsOf(alice));
        Assert.Equal([youngBlock], DoneOf(alice));
        Assert.Empty(SessionsOf(bob));
        Assert.Empty(ReviewsOf(bob));
        Assert.Empty(DoneOf(bob));
        Assert.Equal([aliceGoal], GoalsOf(alice));
        Assert.Equal([bobGoal], GoalsOf(bob));
    }

    // #524: also for someone who never comes back
    [Fact]
    public void PlannedBlocks_GoAfterFourteenDays()
    {
        var (user, _) = NewUser();
        var goal = AddGoal(user);
        var today = SharedKernel.StudyDay.Of(DateTime.UtcNow);
        DateOnly[] days = [today.AddDays(1), today, today.AddDays(-SessionRetention.PlannedDays), today.AddDays(-SessionRetention.PlannedDays - 1), today.AddDays(-200)];
        Execute(db =>
        {
            db.PlannedBlocks.AddRange(days.Select(day =>
                Domain.PlannedBlock.Create(user, day, new KeptBlock(Guid.NewGuid(), goal, new Block(Guid.NewGuid(), 10), BlockReasonKind.New), 0)));
            return db.SaveChanges();
        });

        Run(batchSize: 1);

        Assert.Equal(days.Take(3), Execute(db => db.PlannedBlocks.IgnoreQueryFilters().Where(block => block.OwnerId == user)
            .Select(block => block.StudyDay).ToList()).OrderDescending());
    }

    // #524: the goals stay, and a plan worked out before the cleanup can't be stored over it
    [Fact]
    public async Task PlanOfSomeoneGoneForFifteenDays_KeepsNoOldDays()
    {
        var (gone, recent) = (NewUser().User, NewUser().User);
        var today = SharedKernel.StudyDay.Of(DateTime.UtcNow);
        var (goal, lastVisit) = (AddGoal(gone), today.AddDays(-SessionRetention.PlannedDays - 1));
        AddMemory(gone, goal, lastVisit);
        AddMemory(recent, AddGoal(recent), today.AddDays(-SessionRetention.PlannedDays));
        using var scope = service.Services.CreateScope();
        var plans = scope.ServiceProvider.GetRequiredService<Application.IKeptPlans>();
        var before = await plans.ReadAsync(gone, lastVisit, Cancel);

        Run(batchSize: 1);

        Assert.Equal([today.AddDays(-SessionRetention.PlannedDays)], DaysOf(gone));
        Assert.Equal(2, DaysOf(recent).Count);
        Assert.Equal(goal, Assert.Single((await plans.ReadAsync(gone, lastVisit, Cancel)).Goals).LearningGoalId);
        Assert.False(await plans.TryStoreAsync(gone, before, Cancel));
    }

    [Fact]
    public void PlanOfSomeoneGoneForMonths_KeepsNoDaysAtAll()
    {
        var (gone, _) = NewUser();
        AddMemory(gone, AddGoal(gone), SharedKernel.StudyDay.Of(DateTime.UtcNow).AddDays(-90));

        Run();

        Assert.Empty(DaysOf(gone));
    }

    // The planner may look back a few weeks
    [Fact]
    public void RowsOfTheLastWeeksAndMonths_Stay()
    {
        var (user, _) = NewUser();
        var goal = AddGoal(user);
        var now = DateTime.UtcNow;
        DateTime[] ends = [now.AddHours(-1), now.AddDays(-1), now.AddDays(-7), now.AddDays(-28), now.AddDays(-56), now.AddMonths(-6), now.AddMonths(-11)];
        var sessions = ends.Select(end => AddEnded(user, goal, end)).ToHashSet();
        var blocks = ends.Select(end => AddDone(user, goal, end)).ToHashSet();

        Run();

        Assert.Equal(sessions, SessionsOf(user).ToHashSet());
        Assert.Equal(blocks, DoneOf(user).ToHashSet());
    }

    [Fact]
    public async Task RunningSession_StaysHoweverOldItIs()
    {
        var (user, token) = NewUser();
        var goal = AddGoal(user);
        var topic = AddTopic(user, token, 30);
        var running = Add(user, goal, topic, DateTime.UtcNow.AddYears(-2), end: null);

        Run();

        Assert.Equal([running], SessionsOf(user));
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(token, "/sessions/active"));
    }

    [Fact]
    public void MoreRowsThanOneBatch_AllGo()
    {
        var (user, _) = NewUser();
        var goal = AddGoal(user);
        for (var day = 1; day <= 5; day++)
        {
            AddEnded(user, goal, Cutoff.AddDays(-day));
            AddDone(user, goal, Cutoff.AddDays(-day));
        }

        Run(batchSize: 2);

        Assert.Empty(SessionsOf(user));
        Assert.Empty(DoneOf(user));
    }

    [Fact]
    public async Task TodayAndWeek_AreTheSameWithoutTheOldRows()
    {
        var (user, token) = NewUser();
        var goal = AddGoal(user);
        var topics = new[] { AddTopic(user, token, 10), AddTopic(user, token, 40), AddTopic(user, token, 80) };
        foreach (var topic in topics)
        {
            AddEnded(user, goal, Cutoff.AddDays(-3), topic: topic);
            AddEnded(user, goal, Cutoff.AddDays(-2), abort: true, topic: topic);
            AddDone(user, goal, Cutoff.AddDays(-3), topic);
        }

        // One block done and one broken off today, both shape the plan
        var plan = await PlanAsync(token);
        await FinishAsync(token, plan.Blocks[0].Id, "complete");
        await FinishAsync(token, (await PlanAsync(token)).Blocks.First(block => !block.Done).Id, "abort");
        var (today, week) = (await TextAsync(token, "/plan/today"), await TextAsync(token, "/plan/week"));

        Run();

        Assert.Equal(2, SessionsOf(user).Count);
        Assert.Single(DoneOf(user));
        Assert.Equal(today, await TextAsync(token, "/plan/today"));
        Assert.Equal(week, await TextAsync(token, "/plan/week"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DeletedSession_AnswersLikeOneThatNeverWas(bool bonus)
    {
        var (user, token) = NewUser();
        var goal = AddGoal(user);
        var session = AddEnded(user, goal, Cutoff - Margin, topic: AddTopic(user, token, 30), bonus: bonus);
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(token, $"/sessions/{session}/result"));

        Run();

        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(token, $"/sessions/{session}"));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(token, $"/sessions/{session}/result"));
        using var client = ClientFor(token);
        foreach (var action in new[] { "advance", "complete", "abort", "review", "activity" })
        {
            using var response = await client.PostAsJsonAsync($"/sessions/{session}/{action}", new { step = 1 }, Cancel);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }
    }

    // Two broken off sessions share a block, the younger one still names the deleted one in its review
    [Fact]
    public async Task ResultOfTheYoungerSession_WorksWithoutTheDeletedOne()
    {
        var (user, token) = NewUser();
        var goal = AddGoal(user);
        var topic = AddTopic(user, token, 30);
        var block = new DayBlock(Guid.NewGuid(), goal, new Block(topic, 10, BlockKind.Review), Done: false);
        var (younger, older) = Execute(db =>
        {
            var first = Session.Start(Guid.NewGuid(), user, goal, DateOnly.FromDateTime(Cutoff), block, Cutoff - Margin - Margin);
            first.Attach(Review.Create(first.Id, user, 10, ReviewContent.Empty, ReviewSources.None));
            first.Abort(Cutoff - Margin);
            var second = Session.Start(Guid.NewGuid(), user, goal, DateOnly.FromDateTime(Cutoff), block, Cutoff - Margin, previous: first);
            second.Attach(first.Review!.For(second.Id));
            second.Abort(Cutoff + Margin);
            db.Sessions.AddRange(first, second);
            db.SaveChanges();
            return (second.Id, first.Id);
        });

        Run();

        Assert.Equal([younger], SessionsOf(user));
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(token, $"/sessions/{younger}"));
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(token, $"/sessions/{younger}/result"));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(token, $"/sessions/{older}/result"));
    }

    private static (string User, string Token) NewUser()
    {
        var user = $"alice-{Guid.NewGuid():N}";
        return (user, TestTokens.Create(user));
    }

    private void Run(int batchSize = SessionRetention.DefaultBatchSize)
    {
        using var retention = new SessionRetention(
            service.Services.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System, NullLogger<SessionRetention>.Instance);
        retention.RunOnce(Cancel, batchSize);
    }

    private Guid AddGoal(string user) =>
        Execute(db =>
        {
            var goal = LearningGoal.CreateDefault(user, DateTime.UtcNow.AddYears(-2));
            db.LearningGoals.Add(goal);
            db.SaveChanges();
            return goal.Id;
        });

    private void AddMemory(string user, Guid goal, DateOnly lastVisit) =>
        Execute(db =>
        {
            db.PlanMemories.Add(PlanMemory.Create(
                user, new KeptPlan(0, [new KeptGoal(goal, lastVisit)], [new KeptDay(lastVisit, 5, []), new KeptDay(lastVisit.AddDays(1), 0, [])])));
            return db.SaveChanges();
        });

    private List<DateOnly> DaysOf(string user) =>
        [.. Execute(db => db.PlanMemories.IgnoreQueryFilters().AsNoTracking().Single(memory => memory.OwnerId == user)).Days.Select(day => day.StudyDay)];

    private Guid AddTopic(string user, string token, int mastery)
    {
        var topic = Guid.NewGuid();
        Execute(db =>
        {
            db.KnownTopics.Add(KnownTopic.Create(user, topic, LearningGoal.DefaultIdFor(user), hidden: false));
            return db.SaveChanges();
        });
        service.Assessment.Set(token, topic);
        service.LearningEngine.Set(token, topic, mastery, "building");
        return topic;
    }

    private Guid AddEnded(string user, Guid goal, DateTime end, bool abort = false, Guid? topic = null, bool bonus = false) =>
        Add(user, goal, topic ?? Guid.NewGuid(), end.AddMinutes(-10), end, abort, bonus);

    private Guid Add(string user, Guid goal, Guid topic, DateTime start, DateTime? end, bool abort = false, bool bonus = false) =>
        Execute(db =>
        {
            var day = SharedKernel.StudyDay.Of(start);
            var block = new DayBlock(Guid.NewGuid(), goal, new Block(topic, 10, BlockKind.Review), Done: false);
            var session = bonus
                ? Session.StartBonus(Guid.NewGuid(), user, goal, block.Id, day, topic, start)
                : Session.Start(Guid.NewGuid(), user, goal, day, block, start);
            session.Attach(Review.Create(session.Id, user, 10, ReviewContent.Empty, ReviewSources.None));
            if (end is { } endedAt)
            {
                _ = abort ? session.Abort(endedAt) : session.Complete(endedAt);
            }

            db.Sessions.Add(session);
            db.SaveChanges();
            return session.Id;
        });

    private Guid AddDone(string user, Guid goal, DateTime doneAt, Guid? topic = null) =>
        Execute(db =>
        {
            var block = DoneBlock.Create(
                Guid.NewGuid(), user, goal, SharedKernel.StudyDay.Of(doneAt), new Block(topic ?? Guid.NewGuid(), 10, BlockKind.Learn), doneAt);
            db.DoneBlocks.Add(block);
            db.SaveChanges();
            return block.Id;
        });

    private List<Guid> SessionsOf(string user) =>
        Execute(db => db.Sessions.IgnoreQueryFilters().Where(session => session.OwnerId == user).Select(session => session.Id).ToList());

    private List<Guid> ReviewsOf(string user) =>
        Execute(db => db.Reviews.IgnoreQueryFilters().Where(review => review.OwnerId == user).Select(review => review.SessionId).ToList());

    private List<Guid> DoneOf(string user) =>
        Execute(db => db.DoneBlocks.IgnoreQueryFilters().Where(block => block.OwnerId == user).Select(block => block.Id).ToList());

    private List<Guid> GoalsOf(string user) =>
        Execute(db => db.LearningGoals.IgnoreQueryFilters().Where(goal => goal.OwnerId == user).Select(goal => goal.Id).ToList());

    private T Execute<T>(Func<PlanningDbContext, T> action)
    {
        using var scope = service.Services.CreateScope();
        return action(scope.ServiceProvider.GetRequiredService<PlanningDbContext>());
    }

    private HttpClient ClientFor(string token)
    {
        var client = service.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private async Task<HttpStatusCode> StatusAsync(string token, string path)
    {
        using var client = ClientFor(token);
        using var response = await client.GetAsync(path, Cancel);
        return response.StatusCode;
    }

    private async Task<string> TextAsync(string token, string path)
    {
        using var client = ClientFor(token);
        return await client.GetStringAsync(path, Cancel);
    }

    private async Task<Plan> PlanAsync(string token)
    {
        using var client = ClientFor(token);
        return (await client.GetFromJsonAsync<Plan>("/plan/today", Cancel))!;
    }

    private async Task FinishAsync(string token, Guid blockId, string action)
    {
        using var client = ClientFor(token);
        using var started = await client.PostAsJsonAsync("/sessions", new { blockId }, Cancel);
        Assert.Equal(HttpStatusCode.Created, started.StatusCode);
        var session = (await started.Content.ReadFromJsonAsync<Started>(Cancel))!.Id;
        using var ended = await client.PostAsJsonAsync($"/sessions/{session}/{action}", new { }, Cancel);
        Assert.Equal(HttpStatusCode.OK, ended.StatusCode);
    }

    private sealed record Plan(List<PlannedBlock> Blocks);

    private sealed record PlannedBlock(Guid Id, bool Done);

    private sealed record Started(Guid Id);
}