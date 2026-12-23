using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

using Edvaniq.BuildingBlocks.AI;
using Edvaniq.BuildingBlocks.Messaging;
using Edvaniq.Services.Content.Contracts;
using Edvaniq.Services.Content.Infrastructure;
using Edvaniq.Services.Content.Infrastructure.Ai;
using Edvaniq.Services.Planning.Infrastructure;
using Edvaniq.Testing;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

using PlanningGoal = Edvaniq.Services.Planning.Domain.DeletedLearningGoal;

namespace Edvaniq.EventFlowTests;

// The way of a deleted document (#202): Content deletes it and sends DocumentDeleted, Knowledge drops its sections and
// topics and announces the new state, Assessment drops its questions, and every receiver of TopicsChanged forgets the
// topics. The user's other document keeps everything.
[Collection(FlowCollection.Name)]
public sealed class DeletionFlowTests(FlowServices services) : IDisposable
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

    // #540, #541: only Planning knows about the deletion, Content and Knowledge ask for it
    [Fact(Timeout = 180_000)]
    public async Task DeletedLearningGoal_LeavesNothing_TheOtherUserKeepsEverything()
    {
        var (alice, bob) = ($"alice-{Guid.NewGuid():N}", $"bob-{Guid.NewGuid():N}");
        var deleted = await ReadyAsync(TestTokens.Create(alice), Deleted);
        var kept = await ReadyAsync(TestTokens.Create(bob), Kept);
        await WaitForAsync(
            () => Task.FromResult(QuestionDocuments(alice).Count == 1 && QuestionDocuments(bob).Count == 1),
            "Assessment did not take the questions over.");
        var keptTopics = TopicsOf(kept);
        var goal = services.QueryKnowledge(db => db.Topics.IgnoreQueryFilters().First(topic => topic.DocumentId == deleted).LearningGoalId);

        using (var scope = services.Planning.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PlanningDbContext>();
            db.DeletedLearningGoals.Add(PlanningGoal.Of(alice, goal, DateTime.UtcNow));
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await WaitForAsync(
            () => Task.FromResult(DocumentsOf(alice) == 0 && TopicsOf(deleted).Count == 0 && QuestionDocuments(alice).Count == 0),
            "Content, Knowledge or Assessment kept something of the deleted learning goal.");
        foreach (var receiver in services.Receivers)
        {
            await WaitForAsync(() => Task.FromResult(receiver.KnownTopics(alice).Count == 0), $"{receiver} still knows topics of the deleted learning goal.");
        }

        Assert.Equal(1, DocumentsOf(bob));
        Assert.Equal(keptTopics.Order(), TopicsOf(kept).Order());
        Assert.Equal([kept], QuestionDocuments(bob));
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
    private async Task<Guid> ReadyAsync(string token, string text)
    {
        Guid documentId;
        using (var client = ContentClient(token))
        {
            using var response = await client.PostAsJsonAsync("/documents", new { text, confirmation = "material-1" }, TestContext.Current.CancellationToken);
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

    private int DocumentsOf(string user) =>
        services.QueryContent(db => db.Documents.IgnoreQueryFilters().Count(document => document.OwnerId == user));

    private List<Guid> TopicsOf(Guid documentId) =>
        services.QueryKnowledge(db => db.Topics.IgnoreQueryFilters().Where(topic => topic.DocumentId == documentId).Select(topic => topic.Id).ToList());

    // The documents Assessment has questions of.
    private List<Guid> QuestionDocuments(string user) =>
        services.QueryAssessment(db => db.Questions.IgnoreQueryFilters()
            .Where(question => question.OwnerId == user)
            .Select(question => question.DocumentId)
            .Distinct()
            .ToList());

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
}