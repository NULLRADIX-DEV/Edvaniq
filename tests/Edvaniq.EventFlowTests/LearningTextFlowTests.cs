using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using Edvaniq.Testing;

using Microsoft.EntityFrameworkCore;

namespace Edvaniq.EventFlowTests;

// #563: from a subject without material to questions and cards
[Collection(FlowCollection.Name)]
public sealed class LearningTextFlowTests(FlowServices services) : IDisposable
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private readonly FlowSteps steps = new(services);

    private readonly string alice = $"alice-{Guid.NewGuid():N}";

    [Fact(Timeout = 180_000)]
    public async Task ConfirmedTopics_BecomeLearnable_ExactlyAsConfirmed()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var token = TestTokens.Create(alice);
        using var planning = FlowSteps.Client(services.Planning.CreateClient(), token);
        using var content = FlowSteps.Client(services.Content.CreateClient(), token);
        using var knowledge = FlowSteps.Client(services.Knowledge.CreateClient(), token);
        var goal = await IdAsync(await planning.PostAsJsonAsync("/learning-goals", new { kind = "FreeLearning", name = "Biologie" }, cancellationToken));
        var outline = await IdAsync(await content.PostAsJsonAsync("/outlines", new { learningGoalId = goal, subject = "Biologie", weeks = 4 }, cancellationToken));
        await steps.WriteOutlinesAsync(cancellationToken);

        using var confirmed = await content.PutAsJsonAsync(
            $"/outlines/{outline}/confirmation",
            new { topics = new object[] { new { name = "Die Zelle", subtopics = new[] { "Zellkern" } }, new { name = "Genetik", subtopics = Array.Empty<string>() } } },
            cancellationToken);
        Assert.Equal(HttpStatusCode.OK, confirmed.StatusCode);
        var lessons = LessonsOf(await confirmed.Content.ReadFromJsonAsync<JsonElement>(cancellationToken));
        await WaitForAsync(() => Topics().Count == 3, "Knowledge did not take the confirmed topics over.");
        Assert.Equal(["Die Zelle", "Genetik", "Zellkern"], Topics().Select(topic => topic.Name).Order(StringComparer.Ordinal));

        // Renamed while its text still waits
        using var renamed = await knowledge.PatchAsJsonAsync(
            $"/topics/{Topics().Single(topic => topic.Name == "Genetik").Id}", new { name = "Vererbung" }, cancellationToken);
        Assert.Equal(HttpStatusCode.OK, renamed.StatusCode);
        foreach (var lesson in lessons)
        {
            await steps.WriteLessonAsync(lesson.Id, cancellationToken);
        }

        Assert.Equal(
            ["ready", "ready"],
            LessonsOf(await content.GetFromJsonAsync<JsonElement>($"/outlines/{outline}", cancellationToken)).Select(lesson => lesson.Status));
        Assert.Equal(["Die Zelle", "Vererbung", "Zellkern"], Topics().Select(topic => topic.Name).Order(StringComparer.Ordinal));
        var topics = Topics().Select(topic => topic.Id).Order().ToList();
        await WaitForAsync(() => steps.QuestionTopics(alice).Order().SequenceEqual(topics), "Assessment did not take the questions of every topic over.");
        await WaitForAsync(() => CardTopics().SequenceEqual(topics), "Flashcards did not take the cards of every topic over.");
    }

    // #564: nobody confirms anything, and it ends in the first session
    [Fact(Timeout = 180_000)]
    public async Task OneTopic_BecomesLearnable_WithoutAnotherStep()
    {
        var token = TestTokens.Create(alice);
        using var planning = FlowSteps.Client(services.Planning.CreateClient(), token);
        using var content = FlowSteps.Client(services.Content.CreateClient(), token);
        var goal = await IdAsync(await planning.PostAsJsonAsync("/learning-goals", new { kind = "FreeLearning", name = "Fotosynthese" }, Cancel));
        var outline = await IdAsync(await content.PostAsJsonAsync("/outlines", new { learningGoalId = goal, subject = "Fotosynthese", direct = true }, Cancel));

        await steps.WriteOutlinesAsync(Cancel);
        foreach (var lesson in LessonsOf(await content.GetFromJsonAsync<JsonElement>($"/outlines/{outline}", Cancel)))
        {
            await steps.WriteLessonAsync(lesson.Id, Cancel);
        }

        await WaitForAsync(() => Topics().Count == 9, "Knowledge did not take the topics over.");
        var topics = Topics().Select(topic => topic.Id).Order().ToList();
        await WaitForAsync(() => steps.QuestionTopics(alice).Order().SequenceEqual(topics), "Assessment did not take the questions of every topic over.");
        await WaitForAsync(() => CardTopics().SequenceEqual(topics), "Flashcards did not take the cards of every topic over.");

        FlowSteps.PlannedBlock? block = null;
        await FlowSteps.WaitForAsync(
            async () => (block = (await steps.PlanAsync(token, Cancel)).Blocks.FirstOrDefault(entry => entry.LearningGoalId == goal && !entry.Done)) is not null,
            "Today's plan has no block of the goal.");
        Assert.Contains(block!.TopicId, topics);
        using var session = await planning.PostAsJsonAsync("/sessions", new { blockId = block.Id }, Cancel);
        Assert.Equal(HttpStatusCode.Created, session.StatusCode);
    }

    public void Dispose() => steps.Dispose();

    private static async Task<Guid> IdAsync(HttpResponseMessage response)
    {
        using (response)
        {
            Assert.True(response.IsSuccessStatusCode, $"{response.RequestMessage?.RequestUri} answered {response.StatusCode}.");
            return (await response.Content.ReadFromJsonAsync<JsonElement>(Cancel)).GetProperty("id").GetGuid();
        }
    }

    private static List<(Guid Id, string Status)> LessonsOf(JsonElement outline) =>
        [.. outline.GetProperty("topics").EnumerateArray().Select(topic => topic.GetProperty("lesson"))
            .Select(lesson => (lesson.GetProperty("documentId").GetGuid(), lesson.GetProperty("status").GetString()!))];

    private List<(Guid Id, string Name)> Topics() =>
        [.. services.QueryKnowledge(db => db.Topics.IgnoreQueryFilters().AsNoTracking().Where(topic => topic.OwnerId == alice).ToList())
            .Select(topic => (topic.Id, topic.Name))];

    private List<Guid> CardTopics() =>
        [.. services.QueryFlashcards(db => db.Cards.IgnoreQueryFilters().Where(card => card.OwnerId == alice).Select(card => card.TopicId).Distinct().ToList()).Order()];

    private static Task WaitForAsync(Func<bool> condition, string because) => FlowSteps.WaitForAsync(() => Task.FromResult(condition()), because);
}