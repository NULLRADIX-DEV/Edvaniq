using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;

using Edvaniq.Services.Content.Application;
using Edvaniq.Testing;

using Microsoft.EntityFrameworkCore;

using static Edvaniq.EventFlowTests.FlowSteps;

namespace Edvaniq.EventFlowTests;

// #510: the demo shows cards at once, and a review after one practiced question
[Collection(FlowCollection.Name)]
public sealed class DemoFlowTests(FlowServices services) : IDisposable
{
    private const int CardsPerTopic = 4;

    private readonly FlowSteps steps = new(services);

    private readonly string alice = $"alice-{Guid.NewGuid():N}";

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private string Token => TestTokens.Create(alice);

    public void Dispose() => steps.Dispose();

    [Fact]
    public async Task DemoCards_AreDueAtOnce_AndOneWrongAnswerFillsTheReview()
    {
        using var flashcards = Client(services.Flashcards.CreateClient(), Token);
        using var planning = Client(services.Planning.CreateClient(), Token);
        var demo = await CreateDemoAsync(await CreateGoalAsync(planning));

        var today = await flashcards.GetFromJsonAsync<JsonElement>("/cards/today", Cancel);
        var cards = today.GetProperty("cards").EnumerateArray().ToList();
        Assert.Equal((20, 20), (cards.Count, today.GetProperty("remainingDue").GetInt32()));
        Assert.All(cards, card =>
        {
            Assert.Equal("generated", card.GetProperty("origin").GetString());
            Assert.Contains(card.GetProperty("source").GetProperty("documentId").GetGuid(), demo.Documents);
        });
        Assert.DoesNotContain((await PlanWithIdsAsync(planning, Cancel)).Blocks, block => block.Kind == "review");

        var topic = demo.Topics[0];
        var mistake = await SaveMistakeAsync(flashcards, topic);
        var session = await StartReviewAsync(planning, topic);

        var review = session.GetProperty("review").GetProperty("cards");
        Assert.Equal(CardsPerTopic + 1, review.GetProperty("limit").GetInt32());
        Assert.Equal([topic], review.GetProperty("topicIds").EnumerateArray().Select(id => id.GetGuid()));
        Assert.Empty(session.GetProperty("review").GetProperty("questionIds").EnumerateArray());

        var round = await flashcards.GetFromJsonAsync<JsonElement>(
            $"/cards/today?topicId={topic}&limit={CardsPerTopic + 1}&sessionId={session.GetProperty("id").GetGuid()}", Cancel);
        var shown = round.GetProperty("cards").EnumerateArray().ToList();
        Assert.Equal(CardsPerTopic + 1, shown.Count);
        Assert.Equal(CardsPerTopic, shown.Count(card => card.GetProperty("origin").GetString() == "generated"));
        Assert.Equal(mistake, shown.Single(card => card.GetProperty("origin").GetString() == "mistake").GetProperty("id").GetGuid());
    }

    // 5 minutes planned, the first review took 3 of them
    [Fact]
    public async Task ResetOnTheSameDay_ShortensTheReview_ANewGoalHasAllOfIt()
    {
        using var flashcards = Client(services.Flashcards.CreateClient(), Token);
        using var planning = Client(services.Planning.CreateClient(), Token);
        var goal = await CreateGoalAsync(planning);
        var first = await CreateDemoAsync(goal);
        await SaveMistakeAsync(flashcards, first.Topics[0]);
        var session = await StartReviewAsync(planning, first.Topics[0]);
        await SendAsync(planning, $"/sessions/{session.GetProperty("id").GetGuid()}/advance", new { step = 1 }, HttpStatusCode.OK, Cancel);
        await SendAsync(planning, $"/sessions/{session.GetProperty("id").GetGuid()}/complete", new { }, HttpStatusCode.OK, Cancel);

        var again = await ResetDemoAsync();
        await SaveMistakeAsync(flashcards, again.Topics[0]);
        var second = await StartReviewAsync(planning, again.Topics[0]);
        Assert.SkipWhen(
            second.GetProperty("studyDay").GetString() != session.GetProperty("studyDay").GetString(), "A new study day began meanwhile.");
        Assert.Equal(CardsPerTopic, second.GetProperty("review").GetProperty("cards").GetProperty("limit").GetInt32());
        await SendAsync(planning, $"/sessions/{second.GetProperty("id").GetGuid()}/abort", new { }, HttpStatusCode.OK, Cancel);

        using (var deleted = await planning.DeleteAsync($"/learning-goals/{goal}?deleteOwnCards=true", Cancel))
        {
            Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        }

        var fresh = await CreateDemoAsync(await CreateGoalAsync(planning));
        await SaveMistakeAsync(flashcards, fresh.Topics[0]);
        var review = (await StartReviewAsync(planning, fresh.Topics[0])).GetProperty("review").GetProperty("cards");
        Assert.Equal(CardsPerTopic + 1, review.GetProperty("limit").GetInt32());
    }

    private static async Task<Guid> CreateGoalAsync(HttpClient planning) =>
        (await SendAsync(planning, "/learning-goals", new { kind = "FreeLearning", name = "Demo" }, HttpStatusCode.Created, Cancel)).GetProperty("id").GetGuid();

    private async Task<Demo> CreateDemoAsync(Guid goal)
    {
        using var content = Client(services.Content.CreateClient(), Token);
        return await AnalyzeAsync(await SendAsync(content, "/demo", new { learningGoalId = goal }, HttpStatusCode.Created, Cancel));
    }

    // Only test accounts may
    private async Task<Demo> ResetDemoAsync()
    {
        using var content = Client(
            services.Content.CreateClient(), TestTokens.Create(alice, claims: [new Claim("test_double", "true", ClaimValueTypes.Boolean)]));
        var demo = await SendAsync(content, "/demo/reset", new { }, HttpStatusCode.OK, Cancel);

        // An analysis before that would join the old topics
        await WaitForAsync(
            () => Task.FromResult(!services.QueryKnowledge(db => db.Topics.IgnoreQueryFilters().Any(topic => topic.OwnerId == alice))),
            "Knowledge did not remove the topics of the old demo.");
        return await AnalyzeAsync(demo);
    }

    // Until every service has the topics, with their questions and cards
    private async Task<Demo> AnalyzeAsync(JsonElement demo)
    {
        var documents = demo.GetProperty("documents").EnumerateArray().Select(document => document.GetProperty("id").GetGuid()).ToList();
        foreach (var document in documents)
        {
            await steps.AnalyzeAsync(document, Cancel);
        }

        var topics = services.QueryKnowledge(db => db.Topics.IgnoreQueryFilters()
            .Where(topic => topic.DocumentId != null && documents.Contains(topic.DocumentId.Value)).Select(topic => topic.Id).ToList());
        Assert.Equal(DemoReplay.Topics.Count, topics.Count);
        await WaitForAsync(() => Task.FromResult(topics.All(steps.QuestionTopics(alice).Contains)), "Assessment did not take the questions over.");
        foreach (var receiver in services.Receivers)
        {
            await WaitForAsync(() => Task.FromResult(topics.ToHashSet().SetEquals(receiver.KnownTopics(alice))), $"{receiver} does not know exactly the topics of the demo.");
        }

        using var flashcards = Client(services.Flashcards.CreateClient(), Token);
        await WaitForAsync(
            async () =>
            {
                var due = (await flashcards.GetFromJsonAsync<JsonElement>("/cards/due", Cancel)).GetProperty("topics").EnumerateArray()
                    .ToDictionary(topic => topic.GetProperty("topicId").GetGuid(), topic => topic.GetProperty("newCards").GetInt32());
                return topics.All(topic => due.GetValueOrDefault(topic) == CardsPerTopic);
            },
            "The cards of the demo are not due.");
        return new Demo(documents, topics);
    }

    // A shown solution counts as wrong
    private async Task<Guid> SaveMistakeAsync(HttpClient flashcards, Guid topic)
    {
        using var assessment = Client(services.Assessment.CreateClient(), Token);
        var answer = (await SendAsync(assessment, "/attempts", new { topicId = topic }, HttpStatusCode.Created, Cancel)).GetProperty("id").GetGuid();
        var graded = await SendAsync(assessment, $"/attempts/{answer}/answer", new { showSolution = true, responseTimeMs = 5000 }, HttpStatusCode.OK, Cancel);
        Assert.False(graded.GetProperty("correct").GetBoolean());

        using var saved = await flashcards.PostAsJsonAsync("/cards/from-answer", new { answerId = answer }, Cancel);
        Assert.True(saved.IsSuccessStatusCode, $"The mistake was not saved: {saved.StatusCode}");
        return (await saved.Content.ReadFromJsonAsync<JsonElement>(Cancel)).GetProperty("card").GetProperty("id").GetGuid();
    }

    // The answer takes its time through the broker
    private static async Task<JsonElement> StartReviewAsync(HttpClient planning, Guid topic)
    {
        PlannedBlock? review = null;
        await WaitForAsync(
            async () => (review = (await PlanWithIdsAsync(planning, Cancel)).Blocks.Find(block => block is { Kind: "review", Done: false })) is not null,
            "The answer brought no review into today's plan.");
        Assert.Equal(topic, review!.TopicId);
        return await SendAsync(planning, "/sessions", new { blockId = review.Id }, HttpStatusCode.Created, Cancel);
    }

    private sealed record Demo(List<Guid> Documents, List<Guid> Topics);
}