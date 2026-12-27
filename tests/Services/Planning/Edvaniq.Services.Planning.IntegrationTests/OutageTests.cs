using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;

using Edvaniq.Services.Planning.Domain;
using Edvaniq.Services.Planning.Infrastructure;
using Edvaniq.Testing;

using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Services.Planning.IntegrationTests;

// #466: the plan and Jetzt lernen while Flashcards or LearningEngine is down
public sealed class OutageTests(ServiceFactory service) : IClassFixture<ServiceFactory>
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task WithoutFlashcards_ThePlanStays_AndItsNextBlockStarts()
    {
        var (client, token, _) = await UserAsync();
        using var owned = client;
        var before = await GetAsync<Today>(client, "/plan/today");
        var week = await DaysAsync(client);
        service.Calls.Refuse(token, FlashcardsStub.DuePath);

        var during = await GetAsync<Today>(client, "/plan/today");
        var session = await StartAsync(client, during.NextBlockId);

        Assert.Equal((3, true), (before.DueCards, before.CardsAvailable));
        Assert.Equal((null, false), (during.DueCards, during.CardsAvailable));
        Assert.Equal(before.Blocks, during.Blocks);
        Assert.Equal(before.NextBlockId, during.NextBlockId);
        Assert.Equal(during.Blocks[0].TopicId, session.TopicId);
        Assert.NotEmpty(session.Steps);
        service.Calls.Allow(token, FlashcardsStub.DuePath);
        Assert.Equal(week.Skip(1), (await DaysAsync(client)).Skip(1));
        Assert.Equal(3, (await GetAsync<Today>(client, "/plan/today")).DueCards);
    }

    [Fact]
    public async Task WithoutLearningEngine_TheDaysShownStay_AndTheNextBlockStarts()
    {
        var (client, token, topics) = await UserAsync();
        using var owned = client;
        var before = await GetAsync<Today>(client, "/plan/today");
        var week = await DaysAsync(client);
        service.LearningEngine.Unreachable(token);

        var during = await GetAsync<Today>(client, "/plan/today");
        var session = await StartAsync(client, during.NextBlockId);

        Assert.Equal((true, false), (before.MasteryAvailable, during.MasteryAvailable));
        Assert.Equal(topics[^1], FirstLearned(before));
        Assert.Equal(before.Blocks, during.Blocks);
        Assert.Equal(during.Blocks.Single(block => block.Id == during.NextBlockId).TopicId, session.TopicId);
        Assert.NotEmpty(session.Steps);
        service.LearningEngine.Reachable(token);
        Assert.Equal(week.Skip(1), (await DaysAsync(client)).Skip(1));
    }

    [Fact]
    public async Task WithoutLearningEngine_AFirstPlan_TakesTheMaterialInOrder_AndIsNotKept()
    {
        var (client, token, topics) = await UserAsync();
        using var owned = client;
        service.LearningEngine.Unreachable(token);

        var during = await GetAsync<Today>(client, "/plan/today");
        service.LearningEngine.Reachable(token);
        var after = await GetAsync<Today>(client, "/plan/today");

        Assert.Equal((topics[0], topics[^1]), (FirstLearned(during), FirstLearned(after)));
    }

    private static Guid FirstLearned(Today plan) => plan.Blocks.First(block => block.Kind == "learn").TopicId;

    // three topics in the order of the material, the weakest one last
    private async Task<(HttpClient Client, string Token, Guid[] Topics)> UserAsync()
    {
        var name = $"alice-{Guid.NewGuid():N}";
        var token = TestTokens.Create(name);
        var topics = new[] { Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid() };
        using (var scope = service.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PlanningDbContext>();
            db.KnownTopics.AddRange(topics.Select((topic, index) =>
                KnownTopic.Create(name, topic, LearningGoal.DefaultIdFor(name), false, false, index, 1)));
            await db.SaveChangesAsync(Cancel);
        }

        foreach (var (topic, state, mastery) in topics.Zip(["building", "building", "weakness"], [70, 60, 10]))
        {
            service.Assessment.Set(token, topic);
            service.LearningEngine.Set(token, topic, mastery, state);
        }

        service.Flashcards.Set(token, topics[2], 3);
        var client = service.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return (client, token, topics);
    }

    private static async Task<T> GetAsync<T>(HttpClient client, string path)
    {
        using var response = await client.GetAsync(path, Cancel);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<T>(Cancel))!;
    }

    // one text per day of the week
    private static async Task<List<string>> DaysAsync(HttpClient client) =>
        [.. (await GetAsync<Week>(client, "/plan/week")).Days.Select(day => $"{day.StudyDay:O} {string.Join(", ", day.Blocks)}")];

    private static async Task<Session> StartAsync(HttpClient client, Guid? blockId)
    {
        using var response = await client.PostAsJsonAsync("/sessions", new { blockId }, Cancel);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<Session>(Cancel))!;
    }

    private sealed record Today(List<Block> Blocks, bool MasteryAvailable, int? DueCards, bool CardsAvailable, Guid? NextBlockId);

    private sealed record Week(List<Day> Days);

    private sealed record Day(DateOnly StudyDay, List<Block> Blocks);

    private sealed record Block(Guid TopicId, int Minutes, string Kind, Guid Id);

    private sealed record Session(Guid Id, Guid TopicId, List<Step> Steps);

    private sealed record Step(string Kind);
}