using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

using Edvaniq.BuildingBlocks.AI;
using Edvaniq.BuildingBlocks.Messaging;
using Edvaniq.Services.Content.Contracts;
using Edvaniq.Services.Content.Infrastructure;
using Edvaniq.Services.Content.Infrastructure.Ai;
using Edvaniq.Services.Planning.Contracts;
using Edvaniq.Testing;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Edvaniq.EventFlowTests;

// The way of a deleted document (#202): Content deletes it and sends DocumentDeleted, Knowledge drops its sections and
// topics and announces the new state, Assessment drops its questions, and every receiver of TopicsChanged forgets the
// topics. The user's other document keeps everything.
[Collection(FlowCollection.Name)]
public sealed class DeletionFlowTests(FlowServices services, BrowserServices browsers) : IClassFixture<BrowserServices>, IDisposable
{
    private const string Deleted = """
        # Photosynthese
        ## Lichtreaktion
        Licht spaltet Wasser.

        # Zellatmung
        Zucker wird zu Energie.
        """;

    private const string Kept = """
        # Genetik
        Gene werden von Eltern an ihre Kinder vererbt.

        # Evolution
        Arten wandeln sich über viele Generationen.
        """;

    private const string Next = """
        # Zellkern
        Der Zellkern enthält die Erbinformation und steuert alle Vorgänge der Zelle.
        """;

    private const string Goals = "/api/planning/learning-goals";

    // Markers, the time of the last state and the counted usage outlive a goal
    private static readonly string[] Remaining =
    [
        "DeletedLearningGoal", "DeletedDocument", "DeletedTopic", "TopicsSnapshot", "PageCharge", "GenerationCharge", "AiAttempt",

        // Makes a running analysis lose, Knowledge's sweep removes it with the marker
        "TopicSet",
    ];

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

    private readonly IHost ai = SimulatedAi();

    [Fact(Timeout = 180_000)]
    public async Task DeletedDocument_LeavesNoTopicOrQuestion_TheOtherDocumentKeepsItsOwn()
    {
        var alice = $"alice-{Guid.NewGuid():N}";
        var token = TestTokens.Create(alice);
        var deleted = await ReadyAsync(token, Deleted);
        var kept = await ReadyAsync(token, Kept);
        var keptTopics = TopicsOf(kept);
        await FlowServices.WaitForAsync(
            () => Task.FromResult(QuestionDocuments(alice).Count == 2),
            () => $"Assessment did not take the questions of both documents over. {services.QuestionsOf(deleted, alice)}{Environment.NewLine}{services.QuestionsOf(kept, alice)}",
            Timeout);
        await WaitForAsync(
            () => Task.FromResult(new[] { deleted, kept }.All(id => CardsOf(alice, id).Count is > 0 and var count && count == GeneratedCards(id))),
            "Flashcards did not take the cards of both documents over.");
        var keptCards = CardsOf(alice, kept);
        var deletedSummary = await SummaryAsync(token, deleted);
        var keptSummary = await SummaryAsync(token, kept);
        var deletedTopics = TopicsOf(deleted);
        await AnswerAsync(token, alice, deletedTopics);
        await AnswerAsync(token, alice, keptTopics);

        using (var client = ContentClient(token))
        {
            using var response = await client.DeleteAsync($"/documents/{deleted}", TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        }

        // #401: the summary resting on the deleted document goes with it, the other one stays.
        Assert.Equal([keptSummary], services.QueryContent(db => db.TopicSummaries.IgnoreQueryFilters()
            .Where(summary => summary.Id == deletedSummary || summary.Id == keptSummary).Select(summary => summary.Id).ToList()));

        await WaitForAsync(
            () => Task.FromResult(TopicsOf(deleted).Count == 0 && !QuestionDocuments(alice).Contains(deleted)),
            "Knowledge or Assessment kept something of the deleted document.");
        Assert.Equal(0, services.QueryKnowledge(db => db.TopicSections.IgnoreQueryFilters().Count(section => section.DocumentId == deleted)));
        Assert.Equal(keptTopics.Order(), TopicsOf(kept).Order());
        Assert.Equal([kept], QuestionDocuments(alice));
        foreach (var receiver in services.Receivers)
        {
            await WaitForAsync(
                () => Task.FromResult(receiver.KnownTopics(alice).Count == keptTopics.Count),
                $"{receiver} still knows topics of the deleted document.");
        }

        // #543: the learning state goes with its topic
        Assert.Equal(0, RecordsOf(alice, deletedTopics));
        Assert.Equal(1, RecordsOf(alice, keptTopics));

        // #500: generated cards too, and a second deletion changes nothing
        await WaitForAsync(() => Task.FromResult(CardsOf(alice, deleted).Count == 0), "Flashcards kept cards of the deleted document.");
        await DeleteAgainAsync(token, deleted);
        Assert.Equal(keptCards.Order(), CardsOf(alice, kept).Order());
        Assert.Equal(keptTopics.Order(), TopicsOf(kept).Order());
        Assert.Equal([kept], QuestionDocuments(alice));
        Assert.Equal(1, RecordsOf(alice, keptTopics));
    }

    // #519: one call at the web host, every other service cleans up on its own
    [Theory(Timeout = 300_000)]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DeletedLearningGoal_LeavesNothing_OtherGoalsAndUsersKeepTheirs(bool deleteOwnCards)
    {
        using var browser = await browsers.SignedInAsync(Cancel);
        var (goal, otherGoal) = (await CreateGoalAsync(browser, "Biologie"), await CreateGoalAsync(browser, "Genetik"));
        var alice = services.QueryPlanning(db => db.LearningGoals.IgnoreQueryFilters().Single(item => item.Id == goal).OwnerId);
        var bob = $"bob-{Guid.NewGuid():N}";
        var deleted = await LearnAsync(alice, Deleted, goal);
        var kept = await LearnAsync(alice, Kept, otherGoal);
        var ofBob = await LearnAsync(bob, Deleted, goal: null);
        await CreateDemoAsync(alice, goal);
        var session = await PassUnitAsync(alice, goal);

        using (var response = await browser.DeleteAsync($"{Goals}/{goal}?deleteOwnCards={deleteOwnCards}", Cancel))
        {
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        }

        // Gone for the user at once, the other services follow
        Assert.Equal([otherGoal], (await browser.GetFromJsonAsync<List<JsonElement>>(Goals, Cancel))!.Select(item => item.GetProperty("id").GetGuid()));
        var blocks = (await browser.GetFromJsonAsync<JsonElement>("/api/planning/plan/today", Cancel)).GetProperty("blocks").EnumerateArray().ToList();
        Assert.NotEmpty(blocks);
        Assert.All(blocks, block => Assert.Equal(otherGoal, block.GetProperty("learningGoalId").GetGuid()));

        List<Guid> ids = [goal, deleted.Document, .. deleted.Topics];
        string[] mayStay = deleteOwnCards ? Remaining : [.. Remaining, "Card"];
        await FlowServices.WaitForAsync(
            () => Task.FromResult(LeftOf(alice, ids, mayStay).Count == 0),
            () => $"Something of the deleted learning goal is left:{Environment.NewLine}{string.Join(Environment.NewLine, LeftOf(alice, ids, mayStay))}",
            TimeSpan.FromSeconds(90));
        Assert.Equal(deleteOwnCards ? 0 : 1, OwnCards(alice, deleted.Topics));
        Assert.Equal(HttpStatusCode.NotFound, await DemoStatusAsync(alice));

        // SessionCompleted once more, now certainly after the topics are gone
        await RepeatSessionCompletedAsync(session);
        Assert.Empty(LeftOf(alice, ids, mayStay));

        AssertComplete(alice, kept);
        AssertComplete(bob, ofBob);
        await ConfirmedAsync(goal);

        using var again = await browser.DeleteAsync($"{Goals}/{goal}?deleteOwnCards={!deleteOwnCards}", Cancel);
        Assert.Equal(HttpStatusCode.NoContent, again.StatusCode);

        // The deleted goal had the default id, the next one must not get it again
        var next = await CreateGoalAsync(browser, "Zellbiologie");
        Assert.NotEqual(goal, next);
        await LearnAsync(alice, Next, next);
    }

    // #1243: both services look a second time, then their next question brings the confirmation
    private async Task ConfirmedAsync(Guid goal)
    {
        // The topics also go with their documents, maybe before Knowledge knows of the goal
        await WaitForAsync(
            () => Task.FromResult(services.QueryContent(db => db.DeletedLearningGoals.IgnoreQueryFilters().Any(marker => marker.LearningGoalId == goal))
                && services.QueryKnowledge(db => db.DeletedLearningGoals.IgnoreQueryFilters().Any(marker => marker.LearningGoalId == goal))),
            "Content or Knowledge did not hear of the deleted learning goal.");
        var later = new TestTime();
        later.Advance(TimeSpan.FromMinutes(3));
        await ActivatorUtilities.CreateInstance<Edvaniq.Services.Content.Infrastructure.DeletedLearningGoalSweep>(services.Content.Services, later).RunOnceAsync(Cancel);
        await ActivatorUtilities.CreateInstance<Edvaniq.Services.Knowledge.Infrastructure.DeletedLearningGoalSweep>(services.Knowledge.Services, later).RunOnceAsync(Cancel);
        await WaitForAsync(
            () => Task.FromResult(services.QueryPlanning(db => db.DeletedLearningGoals.IgnoreQueryFilters().Single(marker => marker.LearningGoalId == goal))
                is { ContentConfirmedAt: not null, KnowledgeConfirmedAt: not null }),
            "Content or Knowledge did not confirm the deleted learning goal.");
    }

    public void Dispose() => ai.Dispose();

    private IChatClient Chat => ai.Services.GetRequiredService<IChatClient>();

    // Content's AI on the simulated provider.
    private static IHost SimulatedAi()
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        builder.Configuration.AddInMemoryCollection([KeyValuePair.Create("Ai:Provider", (string?)SimulatedChatClient.Provider)]);
        builder.AddContentAi();
        return builder.Build();
    }

    // Pastes the text and runs the worker's steps until the document is ready.
    private async Task<Guid> ReadyAsync(string token, string text, Guid? goal = null)
    {
        Guid documentId;
        using (var client = ContentClient(token))
        {
            using var response = await client.PostAsJsonAsync("/documents", new { text, learningGoalId = goal, confirmation = "material-1" }, TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            documentId = (await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken)).GetProperty("id").GetGuid();
        }

        await ActivatorUtilities.CreateInstance<DocumentSplitter>(services.Content.Services).SplitAsync(documentId, TestContext.Current.CancellationToken);
        await ActivatorUtilities.CreateInstance<DocumentAnalyzer>(services.Content.Services, Chat).AnalyzeAsync(documentId, TestContext.Current.CancellationToken);
        var pools = ActivatorUtilities.CreateInstance<QuestionPools>(services.Content.Services, Chat);
        await WaitForAsync(
            async () => await pools.FinishAsync(documentId, TestContext.Current.CancellationToken),
            "The worker never got the topics from Knowledge.");
        return documentId;
    }

    // A ready summary of a topic with sections of the document, made by the worker from what Knowledge names.
    private async Task<Guid> SummaryAsync(string token, Guid documentId)
    {
        var topic = services.QueryKnowledge(db => db.TopicSections.IgnoreQueryFilters()
            .Where(section => section.DocumentId == documentId).Select(section => section.TopicId).First());
        using (var client = ContentClient(token))
        {
            using var response = await client.PostAsync($"/topics/{topic}/summaries/short", null, TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        }

        await ActivatorUtilities.CreateInstance<SummaryWriter>(services.Content.Services, Chat).WriteWaitingAsync(TestContext.Current.CancellationToken);
        var summary = services.QueryContent(db => db.TopicSummaries.IgnoreQueryFilters().Single(summary => summary.TopicId == topic));
        Assert.Equal(Edvaniq.Services.Content.Domain.SummaryStatus.Ready, summary.Status);
        return summary.Id;
    }

    // One graded answer, on the first topic that has a question
    private async Task AnswerAsync(string token, string user, List<Guid> topics)
    {
        var topic = services.QueryAssessment(db => db.Questions.IgnoreQueryFilters()
            .Where(question => question.OwnerId == user && question.TopicId != null && topics.Contains(question.TopicId.Value))
            .Select(question => question.TopicId)
            .First());
        using var client = services.Assessment.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var asked = await client.PostAsJsonAsync("/attempts", new { topicId = topic }, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Created, asked.StatusCode);
        var attempt = (await asked.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken)).GetProperty("id").GetGuid();
        using var graded = await client.PostAsJsonAsync(
            $"/attempts/{attempt}/answer", new { showSolution = true, responseTimeMs = 5000 }, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, graded.StatusCode);
        await WaitForAsync(() => Task.FromResult(RecordsOf(user, topics) == 1), "LearningEngine has no learning record of the answer.");
    }

    // Over the API, and once more as an event under a new id, or the broker would drop it.
    private async Task DeleteAgainAsync(string token, Guid documentId)
    {
        using var client = ContentClient(token);
        using var response = await client.DeleteAsync($"/documents/{documentId}", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);

        var subject = EventRoute.For(typeof(DocumentDeleted)).Subject;
        var sent = services.QueryContent(db => db.Set<OutboxMessage>().AsNoTracking()
            .Where(message => message.Subject == subject).ToList()).Single(message => message.Payload.Contains($"{documentId}", StringComparison.Ordinal));
        var id = Guid.NewGuid();
        await services.Broker.PublishAsync(new OutgoingMessage(subject, id, sent.Payload), TestContext.Current.CancellationToken);
        bool Handled(DbContext db) => db.Set<InboxMessage>().Any(entry => entry.MessageId == id);
        await WaitForAsync(
            () => Task.FromResult(services.QueryKnowledge(Handled) && services.QueryAssessment(Handled) && services.QueryFlashcards(Handled)),
            "The repeated deletion was not handled everywhere.");
    }

    private List<Guid> CardsOf(string user, Guid documentId) =>
        services.QueryFlashcards(db => db.Cards.IgnoreQueryFilters()
            .Where(card => card.OwnerId == user && card.DocumentId == documentId).Select(card => card.Id).ToList());

    private int GeneratedCards(Guid documentId)
    {
        var subject = EventRoute.For(typeof(ItemsGenerated)).Subject;
        return services.QueryContent(db => db.Set<OutboxMessage>().AsNoTracking().Where(message => message.Subject == subject).ToList())
            .Select(message => JsonSerializer.Deserialize<ItemsGenerated>(message.Payload, JsonSerializerOptions.Web)!)
            .Where(generated => generated.DocumentId == documentId)
            .Sum(generated => generated.Items.Count(item => item.Card is not null));
    }

    private int RecordsOf(string user, List<Guid> topics) =>
        services.QueryLearningEngine(db => db.LearningRecords.IgnoreQueryFilters()
            .Count(record => record.OwnerId == user && topics.Contains(record.TopicId)));

    private HttpClient ContentClient(string token)
    {
        var client = services.Content.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private List<Guid> TopicsOf(Guid documentId) =>
        services.QueryKnowledge(db => db.Topics.IgnoreQueryFilters().Where(topic => topic.DocumentId == documentId).Select(topic => topic.Id).ToList());

    // The documents Assessment has questions of.
    private List<Guid> QuestionDocuments(string user) =>
        services.QueryAssessment(db => db.Questions.IgnoreQueryFilters()
            .Where(question => question.OwnerId == user)
            .Select(question => question.DocumentId)
            .Distinct()
            .ToList());

    private static async Task<Guid> CreateGoalAsync(HttpClient browser, string name)
    {
        using var response = await browser.PostAsJsonAsync(Goals, new { kind = "FreeLearning", name }, Cancel);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>(Cancel)).GetProperty("id").GetGuid();
    }

    // A document with topics, questions and cards, one answer and one card of the user's own
    private async Task<Learned> LearnAsync(string user, string text, Guid? goal)
    {
        var token = TestTokens.Create(user);
        var document = await ReadyAsync(token, text, goal);
        var learned = new Learned(document, TopicsOf(document));
        await FlowServices.WaitForAsync(
            () => Task.FromResult(QuestionTopics(user, learned.Topics) == learned.Topics.Count),
            () => $"Assessment did not take the questions over. {services.QuestionsOf(document, user)}",
            Timeout);
        await WaitForAsync(
            () => Task.FromResult(CardsOf(user, document).Count is > 0 and var count && count == GeneratedCards(document)),
            "Flashcards did not take the cards over.");
        foreach (var receiver in services.Receivers)
        {
            await WaitForAsync(() => Task.FromResult(!learned.Topics.Except(receiver.KnownTopics(user)).Any()), $"{receiver} did not take the topics over.");
        }

        await AnswerAsync(token, user, learned.Topics);
        using var client = Client(services.Flashcards.CreateClient(), token);
        using var card = await client.PostAsJsonAsync("/cards", new { topicId = learned.Topics[0], front = "Eigene Frage", back = "Eigene Antwort" }, Cancel);
        Assert.Equal(HttpStatusCode.Created, card.StatusCode);
        return learned;
    }

    private void AssertComplete(string user, Learned learned)
    {
        Assert.Equal(learned.Topics.Order(), TopicsOf(learned.Document).Order());
        Assert.Equal(learned.Topics.Count, QuestionTopics(user, learned.Topics));
        Assert.Equal(GeneratedCards(learned.Document), CardsOf(user, learned.Document).Count);
        Assert.NotEmpty(CardsOf(user, learned.Document));
        Assert.Equal(1, OwnCards(user, learned.Topics));
        Assert.Equal(1, RecordsOf(user, learned.Topics));
        Assert.All(services.Receivers, receiver => Assert.Empty(learned.Topics.Except(receiver.KnownTopics(user))));
    }

    // The unit of a new topic is finished and the session still runs, so its end introduces the topic
    private async Task<Guid> PassUnitAsync(string user, Guid goal)
    {
        using var client = Client(services.Planning.CreateClient(), TestTokens.Create(user));

        // The default budget only has room for the topic already answered
        using var budget = await client.PutAsJsonAsync("/daily-budget", Enum.GetNames<DayOfWeek>().ToDictionary(day => day, _ => 120), Cancel);
        Assert.Equal(HttpStatusCode.OK, budget.StatusCode);
        var plan = await client.GetFromJsonAsync<JsonElement>("/plan/today", Cancel);
        var block = plan.GetProperty("blocks").EnumerateArray()
            .First(item => item.GetProperty("learningGoalId").GetGuid() == goal && item.GetProperty("kind").GetString() == "learn"
                && RecordsOf(user, [item.GetProperty("topicId").GetGuid()]) == 0);
        using var started = await client.PostAsJsonAsync("/sessions", new { blockId = block.GetProperty("id").GetGuid() }, Cancel);
        Assert.Equal(HttpStatusCode.Created, started.StatusCode);
        var session = await started.Content.ReadFromJsonAsync<JsonElement>(Cancel);
        var id = session.GetProperty("id").GetGuid();
        var unit = session.GetProperty("steps").EnumerateArray().ToList().FindIndex(step => step.GetProperty("kind").GetString() == "introductionUnit");
        Assert.NotEqual(-1, unit);
        for (var step = 1; step <= unit + 1; step++)
        {
            using var advanced = await client.PostAsJsonAsync($"/sessions/{id}/advance", new { step }, Cancel);
            Assert.Equal(HttpStatusCode.OK, advanced.StatusCode);
        }

        return id;
    }

    private async Task RepeatSessionCompletedAsync(Guid session)
    {
        var subject = EventRoute.For(typeof(SessionCompleted)).Subject;
        var sent = services.QueryPlanning(db => db.Set<OutboxMessage>().AsNoTracking()
            .Where(message => message.Subject == subject).ToList()).Single(message => message.Payload.Contains($"{session}", StringComparison.Ordinal));
        Assert.NotEmpty(JsonSerializer.Deserialize<SessionCompleted>(sent.Payload, JsonSerializerOptions.Web)!.IntroducedTopicIds);
        var id = Guid.NewGuid();
        await services.Broker.PublishAsync(new OutgoingMessage(subject, id, sent.Payload), Cancel);
        await WaitForAsync(
            () => Task.FromResult(services.QueryLearningEngine(db => db.Set<InboxMessage>().Any(entry => entry.MessageId == id))),
            "LearningEngine did not handle the repeated end of the session.");
    }

    private async Task CreateDemoAsync(string user, Guid goal)
    {
        using var client = ContentClient(TestTokens.Create(user));
        using var response = await client.PostAsJsonAsync("/demo", new { learningGoalId = goal }, Cancel);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(HttpStatusCode.OK, await DemoStatusAsync(user));
    }

    private async Task<HttpStatusCode> DemoStatusAsync(string user)
    {
        using var client = ContentClient(TestTokens.Create(user));
        using var response = await client.GetAsync("/demo", Cancel);
        return response.StatusCode;
    }

    // Rows of the user in all services that name one of the ids, without the types that may stay
    private List<string> LeftOf(string user, List<Guid> ids, string[] mayStay) =>
        [.. OwnedData.Of(services, user).SelectMany(service => service.Value.Select(row => $"{service.Key} {row}"))
            .Where(row => ids.Any(id => row.Contains($"{id}", StringComparison.OrdinalIgnoreCase)))
            .Where(row => !mayStay.Contains(row.Split(' ', ':')[1]))];

    private int OwnCards(string user, List<Guid> topics) =>
        services.QueryFlashcards(db => db.Cards.IgnoreQueryFilters()
            .Where(card => card.OwnerId == user && card.DocumentId == null).AsEnumerable().Count(card => topics.Contains(card.TopicId)));

    private int QuestionTopics(string user, List<Guid> topics) =>
        services.QueryAssessment(db => db.Questions.IgnoreQueryFilters()
            .Where(question => question.OwnerId == user && question.TopicId != null && topics.Contains(question.TopicId.Value))
            .Select(question => question.TopicId)
            .Distinct()
            .Count());

    private static HttpClient Client(HttpClient client, string token)
    {
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    // Consumers, dispatchers and the worker run in the background.
    private static async Task WaitForAsync(Func<Task<bool>> condition, string because)
    {
        var deadline = DateTime.UtcNow + Timeout;
        while (!await condition())
        {
            Assert.True(DateTime.UtcNow < deadline, because);
            await Task.Delay(200, TestContext.Current.CancellationToken);
        }
    }

    private sealed record Learned(Guid Document, List<Guid> Topics);
}