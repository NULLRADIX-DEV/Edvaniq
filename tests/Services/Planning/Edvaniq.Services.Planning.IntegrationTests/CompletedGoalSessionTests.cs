using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

using Edvaniq.BuildingBlocks.Infrastructure;
using Edvaniq.BuildingBlocks.Messaging;
using Edvaniq.Services.Planning.Contracts;
using Edvaniq.Services.Planning.Domain;
using Edvaniq.Services.Planning.Infrastructure;
using Edvaniq.Testing;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Services.Planning.IntegrationTests;

// #523: a session still running when its goal is completed
public sealed class CompletedGoalSessionTests(ServiceFactory service) : IClassFixture<ServiceFactory>
{
    private static readonly DateOnly Today = SharedKernel.StudyDay.Of(DateTime.UtcNow);

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task RunningSession_EndsWithTheGoal_AndItsAnswersCount()
    {
        var user = NewUser();
        var goal = AddGoal(user);
        var running = await StartAsync(user, goal);
        service.Assessment.SetAnswers(
            user.Token, running.BlockId, new(Guid.NewGuid(), running.TopicId, true, DateTime.UtcNow), new(Guid.NewGuid(), running.TopicId, false, DateTime.UtcNow));
        MoveExam(goal, Today.AddDays(-1));

        await CompleteAsync(user, goal);

        Assert.Equal(new Session(running.Id, running.BlockId, running.TopicId, "aborted", true), await SessionAsync(user, running.Id));
        var sent = Assert.Single(EventsOf(running.Id));
        Assert.Equal((user.Id, false), (sent.UserId, sent.Completed));
        var result = (await user.Client.GetFromJsonAsync<Result>($"/sessions/{running.Id}/result", Cancel))!;
        Assert.Equal(new Result("aborted", 2, 1), result);
    }

    [Fact]
    public async Task EndedSession_CantGoOn_AndAnotherGoalCanStart()
    {
        var user = NewUser();
        var goal = AddGoal(user);
        var running = await StartAsync(user, goal);
        MoveExam(goal, Today.AddDays(-1));

        await CompleteAsync(user, goal);

        Assert.Equal(HttpStatusCode.NoContent, await ActiveAsync(user));
        Assert.Equal(HttpStatusCode.Conflict, await PostAsync(user, $"/sessions/{running.Id}/activity"));
        using var advance = await user.Client.PostAsJsonAsync($"/sessions/{running.Id}/advance", new { step = 1 }, Cancel);
        Assert.Equal(HttpStatusCode.Conflict, advance.StatusCode);
        using var again = await user.Client.PostAsJsonAsync("/sessions", new { blockId = running.BlockId }, Cancel);
        Assert.Equal(HttpStatusCode.NotFound, again.StatusCode);
        await PostAsync(user, $"/sessions/{running.Id}/complete");
        await CompleteAsync(user, goal);
        Assert.Equal("aborted", (await SessionAsync(user, running.Id)).Outcome);
        Assert.Single(EventsOf(running.Id));
        await StartAsync(user, AddGoal(user));
    }

    [Fact]
    public async Task ANewDate_DoesNotBringTheSessionBack()
    {
        var user = NewUser();
        var goal = AddGoal(user);
        var running = await StartAsync(user, goal);
        MoveExam(goal, Today.AddDays(-1));
        await CompleteAsync(user, goal);

        using var changed = await user.Client.PutAsJsonAsync($"/learning-goals/{goal}", new { name = "Mathe", examType = "Klausur", examDate = Today.AddDays(10) }, Cancel);

        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        var session = await SessionAsync(user, running.Id);
        Assert.Equal(("aborted", false), (session.Outcome, session.GoalCompleted));
        Assert.Equal(HttpStatusCode.NoContent, await ActiveAsync(user));
        Assert.Single(EventsOf(running.Id));
    }

    [Fact]
    public async Task SessionOnAnotherGoal_GoesOn()
    {
        var user = NewUser();
        var running = await StartAsync(user, AddGoal(user));
        var over = AddGoal(user);
        MoveExam(over, Today.AddDays(-1));

        await CompleteAsync(user, over);

        Assert.Equal(("running", false), ((await SessionAsync(user, running.Id)).Outcome, (await SessionAsync(user, running.Id)).GoalCompleted));
        Assert.Empty(EventsOf(running.Id));
    }

    [Fact]
    public async Task ARejectedCompletion_LeavesTheSessionAlone()
    {
        var user = NewUser();
        var goal = AddGoal(user);
        var running = await StartAsync(user, goal);

        using var response = await user.Client.PutAsync($"/learning-goals/{goal}/completed", null, Cancel);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("running", (await SessionAsync(user, running.Id)).Outcome);
    }

    [Fact]
    public async Task SignalsWhileCompleting_EndTheSessionOnce()
    {
        for (var round = 0; round < 5; round++)
        {
            var user = NewUser();
            var goal = AddGoal(user);
            var running = await StartAsync(user, goal);
            MoveExam(goal, Today.AddDays(-1));

            var completing = CompleteAsync(user, goal);
            var signals = await Task.WhenAll(new[] { "activity", "complete", "abort" }.Select(signal => PostAsync(user, $"/sessions/{running.Id}/{signal}")));
            await completing;

            Assert.All(signals, status => Assert.True(status < HttpStatusCode.InternalServerError, $"{status}"));
            Assert.Equal(HttpStatusCode.NoContent, await ActiveAsync(user));
            Assert.Single(EventsOf(running.Id));
        }
    }

    private User NewUser()
    {
        var id = $"user-{Guid.NewGuid():N}";
        var token = TestTokens.Create(id);
        var client = service.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return new(id, token, client);
    }

    // With a topic, so the plan has a block for it
    private Guid AddGoal(User user)
    {
        var goal = LearningGoal.Create(Guid.NewGuid(), user.Id, Fields(Today.AddDays(5)), DateTime.UtcNow);
        var topic = Guid.NewGuid();
        Save(db =>
        {
            db.LearningGoals.Add(goal);
            db.KnownTopics.Add(KnownTopic.Create(user.Id, topic, goal.Id, hidden: false));
        });
        service.Assessment.Set(user.Token, topic);
        service.LearningEngine.Set(user.Token, topic, 20);
        return goal.Id;
    }

    // Straight into the database, the API takes no exam in the past
    private void MoveExam(Guid goal, DateOnly exam) =>
        Save(db => db.LearningGoals.IgnoreQueryFilters([ServiceDbContext.OwnerFilter]).Single(entry => entry.Id == goal).Update(Fields(exam), DateTime.UtcNow));

    private static LearningGoalFields Fields(DateOnly exam) =>
        new(LearningGoalKind.ExamPreparation, "Mathe", null, exam, null, LearningGoalFields.DefaultOutputLanguage, null);

    private static async Task<Session> StartAsync(User user, Guid goal)
    {
        var plan = (await user.Client.GetFromJsonAsync<Plan>("/plan/today", Cancel))!;
        using var response = await user.Client.PostAsJsonAsync("/sessions", new { blockId = plan.Blocks.First(block => block.LearningGoalId == goal).Id }, Cancel);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<Session>(Cancel))!;
    }

    private static async Task<Session> SessionAsync(User user, Guid id) => (await user.Client.GetFromJsonAsync<Session>($"/sessions/{id}", Cancel))!;

    private static async Task CompleteAsync(User user, Guid goal)
    {
        using var response = await user.Client.PutAsync($"/learning-goals/{goal}/completed", null, Cancel);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static async Task<HttpStatusCode> ActiveAsync(User user)
    {
        using var response = await user.Client.GetAsync("/sessions/active", Cancel);
        return response.StatusCode;
    }

    private static async Task<HttpStatusCode> PostAsync(User user, string path)
    {
        using var response = await user.Client.PostAsync(path, null, Cancel);
        return response.StatusCode;
    }

    private List<SessionCompleted> EventsOf(Guid session)
    {
        using var scope = service.Services.CreateScope();
        return
        [
            .. scope.ServiceProvider.GetRequiredService<PlanningDbContext>().Set<OutboxMessage>().AsNoTracking()
                .Where(message => message.Subject == $"{InfrastructureExtensions.ServiceKey}.sessioncompleted")
                .ToList()
                .Select(message => JsonSerializer.Deserialize<SessionCompleted>(message.Payload, JsonSerializerOptions.Web)!)
                .Where(sent => sent.SessionId == session),
        ];
    }

    private void Save(Action<PlanningDbContext> change)
    {
        using var scope = service.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PlanningDbContext>();
        change(db);
        db.SaveChanges();
    }

    private sealed record User(string Id, string Token, HttpClient Client);

    private sealed record Plan(List<PlannedBlock> Blocks);

    private sealed record PlannedBlock(Guid Id, Guid LearningGoalId);

    private sealed record Session(Guid Id, Guid BlockId, Guid TopicId, string Outcome, bool? GoalCompleted);

    private sealed record Result(string Outcome, int Answered, int Correct);
}