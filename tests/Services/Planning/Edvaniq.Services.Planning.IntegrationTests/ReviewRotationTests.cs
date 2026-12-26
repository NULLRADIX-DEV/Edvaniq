using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;

using Edvaniq.Services.Planning.Domain;
using Edvaniq.Services.Planning.Infrastructure;
using Edvaniq.Testing;

using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Services.Planning.IntegrationTests;

// #1357: which stored sessions count as a review, seen by the topic of today's review
public sealed class ReviewRotationTests(StudyDayBoundaryTests.ClockedService service) : IClassFixture<StudyDayBoundaryTests.ClockedService>
{
    private static readonly DateOnly Today = new(2026, 11, 18);

    private readonly string user = $"alice-{Guid.NewGuid():N}";
    private readonly Guid heavy = Guid.NewGuid();
    private readonly Guid light = Guid.NewGuid();

    [Fact]
    public async Task FinishedReview_Counts_BrokenOffDoesNot()
    {
        AddTopics();
        Add(Review(user, heavy, Today.AddDays(-2)), session => session.Complete(session.StartedAt.AddMinutes(5)));
        Add(Review(user, light, Today.AddDays(-3)), session => session.Complete(session.StartedAt.AddMinutes(5)));
        Assert.Equal(light, await ReviewTopicAsync());

        Add(Review(user, light, Today.AddDays(-1)), session => session.Abort(session.StartedAt.AddMinutes(5)));
        Assert.Equal(light, await ReviewTopicAsync());

        Add(Review(user, light, Today.AddDays(-1)), session => session.Complete(session.StartedAt.AddMinutes(5)));
        Assert.Equal(heavy, await ReviewTopicAsync());
    }

    [Fact]
    public async Task FinishedBonusReview_Counts()
    {
        AddTopics();
        Add(Review(user, heavy, Today.AddDays(-2)), session => session.Complete(session.StartedAt.AddMinutes(5)));
        Add(Review(user, light, Today.AddDays(-3)), session => session.Complete(session.StartedAt.AddMinutes(5)));
        var start = Noon(Today.AddDays(-1));
        Add(
            Session.StartBonus(Guid.NewGuid(), user, LearningGoal.DefaultIdFor(user), Guid.NewGuid(), Today.AddDays(-1), light, start),
            session => session.Complete(start.AddMinutes(5)));

        Assert.Equal(heavy, await ReviewTopicAsync());
    }

    // 03:50 to 04:10 in Berlin belongs to the day that ended
    [Fact]
    public async Task ReviewOverTheDayBoundary_CountsForItsStudyDay()
    {
        AddTopics();
        Add(Review(user, heavy, Today.AddDays(-1)), session => session.Complete(session.StartedAt.AddMinutes(5)));
        var start = Utc("2026-11-17T02:50:00Z");
        Add(Review(user, light, Today.AddDays(-2), start), session => session.Complete(start.AddMinutes(20)));

        Assert.Equal(light, await ReviewTopicAsync());
    }

    [Fact]
    public async Task ReviewOfAnotherUser_DoesNotCount()
    {
        AddTopics();
        Add(Review(user, light, Today.AddDays(-2)), session => session.Complete(session.StartedAt.AddMinutes(5)));
        Add(Review(user, heavy, Today.AddDays(-3)), session => session.Complete(session.StartedAt.AddMinutes(5)));
        var other = $"bob-{Guid.NewGuid():N}";
        AddGoal(other);
        Add(Review(other, heavy, Today.AddDays(-1)), session => session.Complete(session.StartedAt.AddMinutes(5)));

        Assert.Equal(heavy, await ReviewTopicAsync());
    }

    // heavy waits 1 + 4 days, less than the twice three of light
    [Fact]
    public async Task FirstLearnSession_StartsTheWait()
    {
        AddTopics();
        Add(Review(user, light, Today.AddDays(-3)), session => session.Complete(session.StartedAt.AddMinutes(5)));
        Assert.Equal(heavy, await ReviewTopicAsync());

        var block = new DayBlock(Guid.NewGuid(), LearningGoal.DefaultIdFor(user), new Block(heavy, 15), Done: false);
        Add(
            Session.Start(Guid.NewGuid(), user, block.LearningGoalId, Today.AddDays(-1), block, Noon(Today.AddDays(-1))),
            session => session.Complete(session.StartedAt.AddMinutes(5)));

        Assert.Equal(light, await ReviewTopicAsync());
    }

    private static DateTime Utc(string time) => DateTime.Parse(time, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal);

    private static DateTime Noon(DateOnly day) => day.ToDateTime(new TimeOnly(12, 0), DateTimeKind.Utc);

    private static Session Review(string owner, Guid topic, DateOnly day, DateTime? start = null)
    {
        var goal = LearningGoal.DefaultIdFor(owner);
        return Session.Start(
            Guid.NewGuid(), owner, goal, day, new DayBlock(Guid.NewGuid(), goal, new Block(topic, 5, BlockKind.Review), Done: false), start ?? Noon(day));
    }

    // both introduced, on a tie heavy comes first
    private void AddTopics()
    {
        AddGoal(user);
        var token = TestTokens.Create(user);
        foreach (var (topic, sections) in new[] { (heavy, 5), (light, 1) })
        {
            Execute(db =>
            {
                db.KnownTopics.Add(KnownTopic.Create(user, topic, LearningGoal.DefaultIdFor(user), hidden: false, sections: sections));
                return db.SaveChanges();
            });
            service.Assessment.Set(token, topic);
            service.LearningEngine.Set(token, topic, 60);
        }
    }

    private void AddGoal(string owner) => Execute(db =>
    {
        db.LearningGoals.Add(LearningGoal.CreateDefault(owner, DateTime.UtcNow));
        return db.SaveChanges();
    });

    private void Add(Session session, Func<Session, bool> end)
    {
        Assert.True(end(session));
        Execute(db =>
        {
            db.Sessions.Add(session);
            return db.SaveChanges();
        });
    }

    private async Task<Guid> ReviewTopicAsync()
    {
        service.Clock.Now = new DateTimeOffset(Noon(Today));
        using var client = service.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Create(user));
        using var response = await client.GetAsync("/plan/today", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var plan = await response.Content.ReadFromJsonAsync<Plan>(TestContext.Current.CancellationToken);
        return plan!.Blocks.Single(block => block.Kind == "review").TopicId;
    }

    private T Execute<T>(Func<PlanningDbContext, T> action)
    {
        using var scope = service.Services.CreateScope();
        return action(scope.ServiceProvider.GetRequiredService<PlanningDbContext>());
    }

    private sealed record Plan(List<PlannedBlock> Blocks);

    private sealed record PlannedBlock(Guid TopicId, string Kind);
}