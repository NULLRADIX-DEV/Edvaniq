using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;

using Edvaniq.Services.Planning.Domain;
using Edvaniq.Services.Planning.Infrastructure;
using Edvaniq.Testing;

using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Services.Planning.IntegrationTests;

// #1188: one plan for all learning goals of a user
public sealed class SeveralGoalsTests(ServiceFactory service) : IClassFixture<ServiceFactory>
{
    private static readonly DateOnly Today = SharedKernel.StudyDay.Of(DateTime.UtcNow);

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task PlanAndWeek_ShareTheBudget_AndNameTheGoalOfEachBlock()
    {
        var (user, token) = NewUser();
        var exam = AddGoal(user, "Mathe", Today.AddDays(5));
        var free = AddGoal(user, "Biologie", null);
        var goalOf = new Dictionary<Guid, Guid> { [AddTopic(user, token, exam)] = exam, [AddTopic(user, token, free)] = free };
        using var client = ClientFor(token);

        var today = await GetAsync<Plan>(client, "/plan/today");
        var askedOnce = (service.LearningEngine.RequestsWith(token).Single().PathAndQuery, service.Assessment.RequestsWith(token).Single().PathAndQuery);
        var week = await GetAsync<Week>(client, "/plan/week");

        Assert.Equal(("/mastery", "/question-pools"), askedOnce);
        Assert.Equal(30, today.Blocks.Sum(block => block.Minutes));
        Assert.Equal(new[] { exam, free }.Order(), today.Blocks.Select(block => block.LearningGoalId).Distinct().Order());
        Assert.All(week.Days.SelectMany(day => day.Blocks), block => Assert.Equal(goalOf[block.TopicId], block.LearningGoalId));
        Assert.Equal(today.Blocks, week.Days[0].Blocks);
        Assert.Equal(7, week.Days.Count);
        Assert.All(week.Days.Skip(5).SelectMany(day => day.Blocks), block => Assert.Equal(free, block.LearningGoalId));
        Assert.All(week.Days, day => Assert.Equal(30, day.Blocks.Sum(block => block.Minutes)));

        Assert.Equal((Today.AddDays(5), 5), (today.ExamDate, today.DaysToExam));
        PlannedGoal[] goals = [new(exam, "Mathe", Today.AddDays(5), 5), new(free, "Biologie", null, null)];
        Assert.Equal(goals.OrderBy(goal => goal.Id), today.LearningGoals.OrderBy(goal => goal.Id));
        Assert.Equal(today.LearningGoals, week.LearningGoals);
    }

    [Fact]
    public async Task EveryBlock_CanBeStarted_AndTheSessionHasItsGoal()
    {
        var (user, token) = NewUser();
        AddTopic(user, token, AddGoal(user, "Mathe", Today.AddDays(5)));
        AddTopic(user, token, AddGoal(user, "Biologie", null));
        using var client = ClientFor(token);
        var blocks = (await GetAsync<Plan>(client, "/plan/today")).Blocks;
        Assert.Equal(2, blocks.Select(block => block.LearningGoalId).Distinct().Count());

        // an aborted session still counts as started, reviews stay ahead of learn blocks
        List<PlannedBlock> begun = [];
        foreach (var block in blocks)
        {
            using var started = await client.PostAsJsonAsync("/sessions", new { blockId = block.Id }, Cancel);
            Assert.Equal(HttpStatusCode.Created, started.StatusCode);
            var session = (await started.Content.ReadFromJsonAsync<Session>(Cancel))!;
            Assert.Equal((block.Id, block.LearningGoalId), (session.BlockId, session.LearningGoalId));
            begun.Insert(0, block);
            Assert.Equal(
                [.. begun.OrderBy(entry => entry.Kind == "review" ? 0 : 1), .. blocks.Except(begun)],
                (await GetAsync<Plan>(client, "/plan/today")).Blocks);
            using var aborted = await client.PostAsync($"/sessions/{session.Id}/abort", null, Cancel);
            Assert.Equal(HttpStatusCode.OK, aborted.StatusCode);
        }
    }

    // #528
    [Fact]
    public async Task EveryOpenBlock_HasAReason_WithTheDaysToItsExam()
    {
        var (user, token) = NewUser();
        var (exam, free) = (AddGoal(user, "Mathe", Today.AddDays(5)), AddGoal(user, "Biologie", null));
        AddTopic(user, token, exam);
        AddTopic(user, token, free);
        using var client = ClientFor(token);

        var today = await GetAsync<Reasons>(client, "/plan/today");
        var week = await GetAsync<ReasonWeek>(client, "/plan/week");

        Assert.Equal(today.Blocks, week.Days[0].Blocks);
        Assert.Contains(today.Blocks, block => block.LearningGoalId == exam && block.Kind == "learn");
        Assert.Contains(today.Blocks, block => block.LearningGoalId == free && block.Kind == "learn");
        Assert.All(week.Days.SelectMany((day, inDays) => day.Blocks.Select(block => (Block: block, InDays: inDays))), entry =>
            Assert.Equal(
                entry.Block.Kind == "review" ? new("due", null)
                : entry.Block.LearningGoalId == exam ? new("exam", 5 - entry.InDays)
                : new Reason("continue", null),
                entry.Block.Reason));
    }

    // the split changes with a new goal, the block somebody works on does not
    [Fact]
    public async Task StartedBlock_StaysInThePlan_WhenAnotherGoalJoins()
    {
        var (user, token) = NewUser();
        AddTopic(user, token, AddGoal(user, "Biologie", null));
        using var client = ClientFor(token);
        var block = (await GetAsync<Plan>(client, "/plan/today")).Blocks.First(entry => entry.Minutes == 15);
        using var started = await client.PostAsJsonAsync("/sessions", new { blockId = block.Id }, Cancel);
        Assert.Equal(HttpStatusCode.Created, started.StatusCode);
        var second = AddGoal(user, "Mathe", Today.AddDays(1));
        AddTopic(user, token, second);

        var today = await GetAsync<Plan>(client, "/plan/today");

        Assert.Equal(block, Assert.Single(today.Blocks, entry => entry.Id == block.Id));
        Assert.Equal(block.Id, today.NextBlockId);
        Assert.Contains(today.Blocks, entry => entry.LearningGoalId == second);
        Assert.True(today.Blocks.Sum(entry => entry.Minutes) <= 30);
    }

    [Theory]
    [InlineData(0, "examToday", 0)]
    [InlineData(-1, "examOver", null)]
    public async Task ExamDayAndAfter_AreEmpty_WithTheirReason(int inDays, string reason, int? daysToExam)
    {
        var (user, token) = NewUser();
        AddTopic(user, token, AddGoal(user, "Mathe", Today.AddDays(inDays)));
        using var client = ClientFor(token);

        var today = await GetAsync<Plan>(client, "/plan/today");
        var week = await GetAsync<Week>(client, "/plan/week");

        Assert.Empty(today.Blocks);
        Assert.Equal((reason, "none", daysToExam), (today.EmptyReason, today.DailyGoal, today.DaysToExam));
        Assert.Equal(daysToExam, Assert.Single(today.LearningGoals).DaysToExam);
        Assert.Equal(reason, week.EmptyReason);
        Assert.Empty(Assert.Single(week.Days).Blocks);
    }

    [Fact]
    public async Task OtherUser_NeverSeesTheGoals()
    {
        var (alice, aliceToken) = NewUser();
        var (bob, bobToken) = NewUser();
        var goal = AddGoal(alice, "Geheim", Today.AddDays(5));
        AddTopic(alice, aliceToken, goal);
        var bobsGoal = AddGoal(bob, "Biologie", null);
        AddTopic(bob, bobToken, bobsGoal);
        using var client = ClientFor(bobToken);

        var today = await GetAsync<Plan>(client, "/plan/today");
        var week = await GetAsync<Week>(client, "/plan/week");

        Assert.Equal([bobsGoal], today.LearningGoals.Concat(week.LearningGoals).Select(entry => entry.Id).Distinct());
        Assert.Equal([bobsGoal], today.Blocks.Concat(week.Days.SelectMany(day => day.Blocks)).Select(block => block.LearningGoalId).Distinct());
        Assert.Null(today.ExamDate);
    }

    private static (string User, string Token) NewUser()
    {
        var user = $"user-{Guid.NewGuid():N}";
        return (user, TestTokens.Create(user));
    }

    private HttpClient ClientFor(string token)
    {
        var client = service.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private static async Task<T> GetAsync<T>(HttpClient client, string path)
    {
        using var response = await client.GetAsync(path, Cancel);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<T>(Cancel))!;
    }

    // straight into the database, an exam in the past can't be entered
    private Guid AddGoal(string user, string name, DateOnly? exam)
    {
        var fields = new LearningGoalFields(
            exam is null ? LearningGoalKind.FreeLearning : LearningGoalKind.ExamPreparation, name, null, exam, null, LearningGoalFields.DefaultOutputLanguage, null);
        var goal = LearningGoal.Create(Guid.NewGuid(), user, fields, DateTime.UtcNow);
        Save(db => db.LearningGoals.Add(goal));
        return goal.Id;
    }

    private Guid AddTopic(string user, string token, Guid goal)
    {
        var topic = Guid.NewGuid();
        Save(db => db.KnownTopics.Add(KnownTopic.Create(user, topic, goal, hidden: false)));
        service.Assessment.Set(token, topic);
        service.LearningEngine.Set(token, topic, 20);
        return topic;
    }

    private void Save(Action<PlanningDbContext> change)
    {
        using var scope = service.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PlanningDbContext>();
        change(db);
        db.SaveChanges();
    }

    private sealed record Plan(
        List<PlannedBlock> Blocks, string? EmptyReason, string DailyGoal, Guid? NextBlockId, DateOnly? ExamDate, int? DaysToExam, List<PlannedGoal> LearningGoals);

    private sealed record Week(List<Day> Days, string? EmptyReason, List<PlannedGoal> LearningGoals);

    private sealed record Day(DateOnly StudyDay, List<PlannedBlock> Blocks);

    private sealed record PlannedBlock(Guid TopicId, int Minutes, string Kind, Guid Id, bool Done, Guid LearningGoalId);

    private sealed record Reasons(List<ReasonedBlock> Blocks);

    private sealed record ReasonWeek(List<Reasons> Days);

    private sealed record ReasonedBlock(Guid Id, string Kind, Guid LearningGoalId, Reason? Reason);

    private sealed record Reason(string Kind, int? DaysToExam);

    private sealed record PlannedGoal(Guid Id, string Name, DateOnly? ExamDate, int? DaysToExam);

    private sealed record Session(Guid Id, Guid BlockId, Guid LearningGoalId);
}