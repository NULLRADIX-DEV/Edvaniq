using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

using Edvaniq.BuildingBlocks.Messaging;
using Edvaniq.Services.Assessment.Contracts;
using Edvaniq.Services.LearningEngine.Domain;
using Edvaniq.Services.LearningEngine.Infrastructure;
using Edvaniq.Testing;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Mode = Edvaniq.Services.Assessment.Contracts.Mode;

namespace Edvaniq.Services.LearningEngine.IntegrationTests;

// #551: the answers of a finished short test correct the start of the topics it asked about
public sealed class PlacementStartTests(ServiceFactory service) : IClassFixture<ServiceFactory>
{
    private static readonly DateTime TestAt = DateTime.UtcNow.AddMinutes(-10);

    private readonly string alice = $"alice-{Guid.NewGuid():N}";

    private readonly Guid goal = Guid.NewGuid();

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    // A20
    [Fact]
    public async Task TheShortTest_CorrectsOnlyTheTopicsItAskedAbout()
    {
        var (right, belowRight, wrong, belowWrong) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await KnowAsync(right, belowRight, wrong, belowWrong);
        await RateAsync(3, right, belowRight, wrong, belowWrong);

        await DeliverAsync(Answer(right, true), Answer(right, true), Answer(wrong, false), Answer(wrong, false));

        Assert.Equal((62, "new"), await MasteryAsync(right));
        Assert.Equal((45, "new"), await MasteryAsync(wrong));
        Assert.Equal((50, "new"), await MasteryAsync(belowRight));
        Assert.Equal((50, "new"), await MasteryAsync(belowWrong));

        var list = (await JsonAsync($"/mastery?learningGoalId={goal}")).GetProperty("topics").EnumerateArray()
            .ToDictionary(topic => topic.GetProperty("topicId").GetGuid(), topic => topic.GetProperty("mastery").GetInt32());
        Assert.Equal((62, 45, 50, 50), (list[right], list[wrong], list[belowRight], list[belowWrong]));
    }

    [Fact]
    public async Task WithoutARating_TheTestCorrectsTheDefault_AndPracticeGoesOnFromThere()
    {
        var topic = Guid.NewGuid();
        await KnowAsync(topic);

        await DeliverAsync(Answer(topic, true), Answer(topic, false));
        Assert.Equal((53, "new"), await MasteryAsync(topic));

        await DeliverAsync(Answer(topic, true) with { Source = Mode.Practice, AnsweredAt = TestAt.AddMinutes(5) });
        Assert.Equal((65, "building"), await MasteryAsync(topic));
    }

    // The rating keeps its weight in the start, nobody changes it after the test
    [Fact]
    public async Task AfterTheTest_TheRatingStays()
    {
        var topic = Guid.NewGuid();
        await KnowAsync(topic);
        await RateAsync(5, topic);
        await DeliverAsync(Answer(topic, false), Answer(topic, false));

        await RateAsync(1, topic);

        Assert.Equal((51, "new"), await MasteryAsync(topic));
    }

    private AnswerRecorded Answer(Guid topic, bool correct) =>
        new(AnswerRecorded.CurrentVersion, alice, topic, Guid.NewGuid(), null, Guid.NewGuid(), correct, 2, 7350, null, Mode.Placement, TestAt);

    private async Task KnowAsync(params Guid[] topics)
    {
        using var scope = service.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<LearningEngineDbContext>();
        db.KnownTopics.AddRange(topics.Select(topic => KnownTopic.Create(alice, topic, goal, hidden: false)));
        await db.SaveChangesAsync(Cancel);
    }

    private async Task RateAsync(int rating, params Guid[] topics)
    {
        using var client = Client();
        using var response = await client.PutAsJsonAsync(
            "/self-assessments", new { ratings = topics.Select(topicId => new { topicId, rating }) }, Cancel);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private async Task DeliverAsync(params AnswerRecorded[] answers)
    {
        var broker = service.Services.GetRequiredService<InMemoryTransport>();
        foreach (var answer in answers)
        {
            await broker.PublishAsync(
                new OutgoingMessage(
                    EventRoute.For(typeof(AnswerRecorded)).Subject,
                    Guid.NewGuid(),
                    JsonSerializer.Serialize(answer, JsonSerializerOptions.Web),
                    null),
                Cancel);
        }

        var ids = answers.Select(answer => answer.AnswerId).ToList();
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (Arrived(ids) < ids.Count)
        {
            Assert.True(DateTime.UtcNow < deadline, "The answers were not handled.");
            await Task.Delay(100, Cancel);
        }
    }

    private int Arrived(List<Guid> answerIds)
    {
        using var scope = service.Services.CreateScope();
        return scope.ServiceProvider.GetRequiredService<LearningEngineDbContext>()
            .LearningRecords.IgnoreQueryFilters().Count(record => answerIds.Contains(record.AnswerId));
    }

    private async Task<(int Mastery, string? State)> MasteryAsync(Guid topic)
    {
        var standing = await JsonAsync($"/mastery/{topic}");
        return (standing.GetProperty("mastery").GetInt32(), standing.GetProperty("state").GetString());
    }

    private async Task<JsonElement> JsonAsync(string path)
    {
        using var client = Client();
        return await client.GetFromJsonAsync<JsonElement>(path, Cancel);
    }

    private HttpClient Client()
    {
        var client = service.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Create(alice));
        return client;
    }
}