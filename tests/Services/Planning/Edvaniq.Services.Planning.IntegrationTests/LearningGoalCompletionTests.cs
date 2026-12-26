using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

using Edvaniq.BuildingBlocks.Infrastructure;
using Edvaniq.Services.Planning.Application;
using Edvaniq.Services.Planning.Domain;
using Edvaniq.Services.Planning.Infrastructure;
using Edvaniq.Testing;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Services.Planning.IntegrationTests;

// #520: after the exam a goal ends or gets a new date
public sealed class LearningGoalCompletionTests(ServiceFactory service) : IClassFixture<ServiceFactory>
{
    private static readonly DateOnly Today = SharedKernel.StudyDay.Of(DateTime.UtcNow);

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task List_NamesTheStatusOfEveryGoal()
    {
        var (user, token) = NewUser();
        var over = AddGoal(user, "Vorbei", Today.AddDays(-1));
        var today = AddGoal(user, "Heute", Today);
        var ahead = AddGoal(user, "Bald", Today.AddDays(5));
        var free = AddGoal(user, "Frei", null);
        var completed = AddGoal(user, "Beendet", Today.AddDays(-1));
        using var client = ClientFor(token);
        await CompleteAsync(client, completed);

        var goals = await GetAsync<List<Goal>>(client, "/learning-goals");

        Assert.Equal(
            new Dictionary<Guid, string>
            {
                [over] = "needsDecision",
                [today] = "active",
                [ahead] = "active",
                [free] = "active",
                [completed] = "completed",
            },
            goals.ToDictionary(goal => goal.Id, goal => goal.Status));
    }

    // #449: Flashcards leaves their cards out
    [Fact]
    public async Task CompletedGoals_AreOnlyTheOnesTheUserEnded()
    {
        var (user, token) = NewUser();
        var goal = AddGoal(user, "Mathe", Today.AddDays(-1));
        AddGoal(user, "Vorbei", Today.AddDays(-1));
        AddGoal(user, "Frei", null);
        using var client = ClientFor(token);
        using var other = ClientFor(NewUser().Token);
        Assert.Empty(await GetAsync<List<Guid>>(client, "/learning-goals/completed"));

        await CompleteAsync(client, goal);

        Assert.Equal([goal], await GetAsync<List<Guid>>(client, "/learning-goals/completed"));
        Assert.Empty(await GetAsync<List<Guid>>(other, "/learning-goals/completed"));

        using var reopened = await ChangeDateAsync(client, goal, Today.AddDays(10));
        Assert.Equal(HttpStatusCode.OK, reopened.StatusCode);
        Assert.Empty(await GetAsync<List<Guid>>(client, "/learning-goals/completed"));
    }

    [Fact]
    public async Task Completing_TakesTheGoalOutOfThePlan_AndTheOtherOneKeepsTheBudget()
    {
        var (user, token) = NewUser();
        var over = AddGoal(user, "Vorbei", Today.AddDays(-1));
        AddTopic(user, token, over);
        var open = AddGoal(user, "Offen", null);
        AddTopic(user, token, open);
        using var client = ClientFor(token);

        var completed = await CompleteAsync(client, over);
        var plan = await GetAsync<Plan>(client, "/plan/today");
        var week = await GetAsync<Week>(client, "/plan/week");

        Assert.Equal((over, "completed"), (completed.Id, completed.Status));
        Assert.Equal(completed, await GetAsync<Goal>(client, $"/learning-goals/{over}"));
        Assert.Equal(30, plan.Blocks.Sum(block => block.Minutes));
        Assert.Equal([open], plan.LearningGoals.Concat(week.LearningGoals).Select(goal => goal.Id).Distinct());
        Assert.Equal([open], plan.Blocks.Concat(week.Days.SelectMany(day => day.Blocks)).Select(block => block.LearningGoalId).Distinct());
    }

    [Fact]
    public async Task CompletingTwice_AnswersTheSame()
    {
        var (user, token) = NewUser();
        var goal = AddGoal(user, "Vorbei", Today.AddDays(-1));
        using var client = ClientFor(token);

        Assert.Equal(await CompleteAsync(client, goal), await CompleteAsync(client, goal));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    [InlineData(null)]
    public async Task BeforeTheEndOfTheExamDay_AGoalCantBeCompleted(int? inDays)
    {
        var (user, token) = NewUser();
        var goal = AddGoal(user, "Offen", inDays is { } days ? Today.AddDays(days) : null);
        using var client = ClientFor(token);

        using var response = await client.PutAsync($"/learning-goals/{goal}/completed", null, Cancel);
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Cancel));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("Dieses Lernziel kannst du erst nach dem Prüfungstermin beenden.", problem.RootElement.GetProperty("title").GetString());
        Assert.Equal("active", (await GetAsync<Goal>(client, $"/learning-goals/{goal}")).Status);
    }

    // Works from both states, a user may think again after ending a goal
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ANewDate_PlansTheGoalFromToday(bool completedBefore)
    {
        var (user, token) = NewUser();
        var goal = AddGoal(user, "Mathe", Today.AddDays(-1));
        AddTopic(user, token, goal);
        using var client = ClientFor(token);
        if (completedBefore)
        {
            await CompleteAsync(client, goal);
        }

        Assert.Empty((await GetAsync<Plan>(client, "/plan/today")).Blocks);

        using var response = await ChangeDateAsync(client, goal, Today.AddDays(10));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("active", (await response.Content.ReadFromJsonAsync<Goal>(Cancel))!.Status);
        var plan = await GetAsync<Plan>(client, "/plan/today");
        Assert.Equal([goal], plan.Blocks.Select(block => block.LearningGoalId).Distinct());
        Assert.Equal([goal], plan.LearningGoals.Select(entry => entry.Id));
    }

    [Fact]
    public async Task ANewDateInThePast_IsRejected_AndTheGoalStaysCompleted()
    {
        var (user, token) = NewUser();
        var goal = AddGoal(user, "Mathe", Today.AddDays(-7));
        using var client = ClientFor(token);
        var completed = await CompleteAsync(client, goal);

        using var response = await ChangeDateAsync(client, goal, Today.AddDays(-1));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(completed, await GetAsync<Goal>(client, $"/learning-goals/{goal}"));
    }

    // Also when the deletion comes between reading and saving
    [Fact]
    public async Task ADeletedGoal_CantBeCompleted()
    {
        var (user, token) = NewUser();
        var goal = AddGoal(user, "Mathe", Today.AddDays(-1));
        using var client = ClientFor(token);
        using var late = service.Services.CreateScope();
        var (_, loaded) = await LoadAsync(late, goal);
        using var deleted = await client.DeleteAsync($"/learning-goals/{goal}", Cancel);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);

        using var response = await client.PutAsync($"/learning-goals/{goal}/completed", null, Cancel);
        Assert.True(loaded.Complete(DateTime.UtcNow));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.False(await late.ServiceProvider.GetRequiredService<ILearningGoals>().TrySaveAsync(Cancel));
        Assert.Empty(await GetAsync<List<Goal>>(client, "/learning-goals"));
    }

    // The default goal is planned even when it isn't stored
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheDefaultGoal_StaysOutOfThePlan_OnceCompletedOrDeleted(bool deletedBefore)
    {
        var (user, token) = NewUser();
        using var client = ClientFor(token);
        if (deletedBefore)
        {
            var first = AddGoal(user, "Gelöscht", null, LearningGoal.DefaultIdFor(user));
            AddTopic(user, token, first);
            using var deleted = await client.DeleteAsync($"/learning-goals/{first}", Cancel);
            Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        }

        var goal = AddGoal(user, "Beendet", Today.AddDays(-1), LearningGoal.DefaultIdFor(user, deletedBefore ? 1 : 0));
        AddTopic(user, token, goal);
        await CompleteAsync(client, goal);

        var alone = await GetAsync<Plan>(client, "/plan/today");
        Assert.Equal((0, 0), (alone.Blocks.Count, alone.LearningGoals.Count));

        var open = AddGoal(user, "Offen", null);
        AddTopic(user, token, open);
        var plan = await GetAsync<Plan>(client, "/plan/today");
        var week = await GetAsync<Week>(client, "/plan/week");
        Assert.Equal([open], plan.Blocks.Concat(week.Days.SelectMany(day => day.Blocks)).Select(block => block.LearningGoalId).Distinct());
    }

    // Both devices read the goal before either saves
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ANewDate_WinsOverCompletingAtTheSameTime(bool dateFirst)
    {
        var (user, token) = NewUser();
        var goal = AddGoal(user, "Mathe", Today.AddDays(-1));
        AddTopic(user, token, goal);
        using var client = ClientFor(token);
        using var phone = service.Services.CreateScope();
        using var laptop = service.Services.CreateScope();
        var (moving, moved) = await LoadAsync(phone, goal);
        var (ending, ended) = await LoadAsync(laptop, goal);
        moved.Update(Fields("Mathe", Today.AddDays(10)), DateTime.UtcNow);
        Assert.True(ended.Complete(DateTime.UtcNow));

        PlanningDbContext[] order = dateFirst ? [moving, ending] : [ending, moving];
        foreach (var db in order)
        {
            Assert.Equal(1, await db.SaveChangesAsync(Cancel));
        }

        var stored = await GetAsync<Goal>(client, $"/learning-goals/{goal}");
        Assert.Equal((Today.AddDays(10), "active"), (stored.ExamDate, stored.Status));
        Assert.Equal([goal], (await GetAsync<Plan>(client, "/plan/today")).Blocks.Select(block => block.LearningGoalId).Distinct());
    }

    private static async Task<Goal> CompleteAsync(HttpClient client, Guid goal)
    {
        using var response = await client.PutAsync($"/learning-goals/{goal}/completed", null, Cancel);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<Goal>(Cancel))!;
    }

    private static Task<HttpResponseMessage> ChangeDateAsync(HttpClient client, Guid goal, DateOnly exam) =>
        client.PutAsJsonAsync($"/learning-goals/{goal}", new { name = "Mathe", examType = "Klausur", examDate = exam }, Cancel);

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

    // Straight into the database, the API takes no exam in the past
    private Guid AddGoal(string user, string name, DateOnly? exam, Guid? id = null)
    {
        var goal = LearningGoal.Create(id ?? Guid.NewGuid(), user, Fields(name, exam), DateTime.UtcNow);
        Save(db => db.LearningGoals.Add(goal));
        return goal.Id;
    }

    private void MoveExam(Guid goal, DateOnly exam) =>
        Save(db => db.LearningGoals.IgnoreQueryFilters([ServiceDbContext.OwnerFilter]).Single(entry => entry.Id == goal).Update(Fields("Mathe", exam), DateTime.UtcNow));

    private static async Task<(PlanningDbContext Db, LearningGoal Goal)> LoadAsync(IServiceScope scope, Guid goal)
    {
        var db = scope.ServiceProvider.GetRequiredService<PlanningDbContext>();
        return (db, await db.LearningGoals.IgnoreQueryFilters([ServiceDbContext.OwnerFilter]).SingleAsync(entry => entry.Id == goal, Cancel));
    }

    private static LearningGoalFields Fields(string name, DateOnly? exam) => new(
        exam is null ? LearningGoalKind.FreeLearning : LearningGoalKind.ExamPreparation, name, null, exam, null, LearningGoalFields.DefaultOutputLanguage, null);

    private void AddTopic(string user, string token, Guid goal)
    {
        var topic = Guid.NewGuid();
        Save(db => db.KnownTopics.Add(KnownTopic.Create(user, topic, goal, hidden: false)));
        service.Assessment.Set(token, topic);
        service.LearningEngine.Set(token, topic, 20);
    }

    private void Save(Action<PlanningDbContext> change)
    {
        using var scope = service.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PlanningDbContext>();
        change(db);
        db.SaveChanges();
    }

    private sealed record Goal(Guid Id, string Name, DateOnly? ExamDate, DateTime? UpdatedAt, string Status);

    private sealed record Plan(List<PlannedBlock> Blocks, List<PlannedGoal> LearningGoals);

    private sealed record Week(List<Day> Days, List<PlannedGoal> LearningGoals);

    private sealed record Day(List<PlannedBlock> Blocks);

    private sealed record PlannedBlock(Guid Id, int Minutes, Guid LearningGoalId);

    private sealed record PlannedGoal(Guid Id);
}