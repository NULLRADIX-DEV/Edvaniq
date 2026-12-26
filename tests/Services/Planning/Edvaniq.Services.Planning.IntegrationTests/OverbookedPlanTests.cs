using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;

using Edvaniq.Services.Planning.Domain;
using Edvaniq.Services.Planning.Infrastructure;
using Edvaniq.Testing;

using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Services.Planning.IntegrationTests;

// #514: the hint and the share of today at each goal
public sealed class OverbookedPlanTests(ServiceFactory service) : IClassFixture<ServiceFactory>
{
    private static readonly DateOnly Today = SharedKernel.StudyDay.Of(DateTime.UtcNow);

    private readonly string user = $"alice-{Guid.NewGuid():N}";

    [Fact]
    public async Task TodayAndWeek_NameTheGoalShortOfTime_ButNotWithoutLearningEngine()
    {
        var token = TestTokens.Create(user);
        var (close, far, free) = (AddGoal("Mathe", Today.AddDays(2)), AddGoal("Bio", Today.AddDays(30)), AddGoal("Frei", null));
        AddTopic(token, close, 60, "building");
        var unseen = AddTopic(token, close, 50, "new");
        AddTopic(token, far, 50, "new");
        AddTopic(token, free, 50, "new");
        using var client = service.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        var today = await GetAsync(client, "/plan/today");
        var week = await GetAsync(client, "/plan/week");
        service.LearningEngine.Unreachable(token);
        var during = await GetAsync(client, "/plan/today");

        foreach (var plan in new[] { today, week })
        {
            Assert.Equal(3, plan.Count);
            Assert.Equal("examTooClose", plan[close].Overbooked?.Cause);
            Assert.Equal([unseen], plan[close].Overbooked!.TopicIds);
            Assert.Null(plan[far].Overbooked);
            Assert.Null(plan[free].Overbooked);
            Assert.Equal(30, plan.Values.Sum(goal => goal.MinutesToday));
            Assert.True(plan[close].MinutesToday > plan[far].MinutesToday);
        }

        Assert.All(during.Values, goal => Assert.Null(goal.Overbooked));
        Assert.Equal(today.Values.Select(goal => (goal.Id, goal.MinutesToday)), during.Values.Select(goal => (goal.Id, goal.MinutesToday)));
    }

    private Guid AddGoal(string name, DateOnly? exam)
    {
        var fields = new LearningGoalFields(
            exam is null ? LearningGoalKind.FreeLearning : LearningGoalKind.ExamPreparation, name, null, exam, null, LearningGoalFields.DefaultOutputLanguage, null);
        var goal = LearningGoal.Create(Guid.NewGuid(), user, fields, DateTime.UtcNow);
        Save(db => db.LearningGoals.Add(goal));
        return goal.Id;
    }

    private Guid AddTopic(string token, Guid goal, int mastery, string state)
    {
        var topic = Guid.NewGuid();
        Save(db => db.KnownTopics.Add(KnownTopic.Create(user, topic, goal, hidden: false)));
        service.Assessment.Set(token, topic);
        service.LearningEngine.Set(token, topic, mastery, state);
        return topic;
    }

    private void Save(Action<PlanningDbContext> change)
    {
        using var scope = service.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PlanningDbContext>();
        change(db);
        db.SaveChanges();
    }

    private static async Task<Dictionary<Guid, Goal>> GetAsync(HttpClient client, string path)
    {
        using var response = await client.GetAsync(path, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var plan = (await response.Content.ReadFromJsonAsync<Plan>(TestContext.Current.CancellationToken))!;
        return plan.LearningGoals.ToDictionary(goal => goal.Id);
    }

    private sealed record Plan(List<Goal> LearningGoals);

    private sealed record Goal(Guid Id, int MinutesToday, Hint? Overbooked);

    private sealed record Hint(string Cause, List<Guid> TopicIds);
}