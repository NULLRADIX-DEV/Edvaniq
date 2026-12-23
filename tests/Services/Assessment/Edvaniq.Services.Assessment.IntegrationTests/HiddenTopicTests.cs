using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

using Edvaniq.BuildingBlocks.Contracts;
using Edvaniq.BuildingBlocks.Messaging;
using Edvaniq.Services.Assessment.Domain;
using Edvaniq.Services.Assessment.Infrastructure;
using Edvaniq.Services.Knowledge.Contracts;
using Edvaniq.Testing;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Services.Assessment.IntegrationTests;

// #389: a hidden topic asks no question in any quiz, shown again it asks the same ones as before.
// #542: only a topic named as deleted loses its questions, a missing one just asks none.
// Knowledge names the subtopics of a hidden topic as hidden too (TopicsChangedEvents), so they need nothing here.
public sealed class HiddenTopicTests(ServiceFactory service) : IClassFixture<ServiceFactory>
{
    private const string Consumer = $"{InfrastructureExtensions.ServiceKey}-TopicsChangedHandler";

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);
    private static readonly DateTime First = new(2026, 11, 15, 9, 0, 0, 123, 456, DateTimeKind.Utc);

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private InMemoryTransport Broker => service.Services.GetRequiredService<InMemoryTransport>();

    [Fact]
    public async Task HiddenTopic_AsksNothingAnywhere_ShownAgain_AsksItsQuestionsAgain()
    {
        var alice = User.New("alice");
        var goal = Guid.NewGuid();
        var (topic, other) = (Guid.NewGuid(), Guid.NewGuid());
        await DeliverAsync(new TopicsChanged(alice.Id, goal, First, [topic, other], []));
        var questions = await AddQuestionsAsync(alice, topic);
        await AddQuestionsAsync(alice, other);
        var block = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.OK, (await PostAsync(alice, "/quizzes", new { topicId = topic, blockId = block, size = 3 })).Status);

        await DeliverAsync(new TopicsChanged(alice.Id, goal, First.AddSeconds(1), [other], [topic]));

        Assert.Equal(HttpStatusCode.NotFound, (await PostAsync(alice, "/attempts", new { topicId = topic })).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await PostAsync(alice, "/check-questions", new { topicId = topic })).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await PostAsync(alice, "/quizzes", new { topicId = topic, blockId = Guid.NewGuid(), size = 3 })).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await PostAsync(alice, "/quizzes", new { topicId = topic, blockId = block, size = 3 })).Status);
        service.LearningEngine.Weaknesses(alice.Token, topic, other);
        var (status, weaknesses) = await PostAsync(alice, "/quizzes/weaknesses", new { learningGoalId = goal, size = 4 });
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.All(weaknesses!.Value.GetProperty("questions").EnumerateArray(), question =>
            Assert.Equal(other, question.GetProperty("topicId").GetGuid()));
        Assert.Equal(questions.Count, Query(db => db.Questions.IgnoreQueryFilters().Count(question => question.TopicId == topic)));

        await DeliverAsync(new TopicsChanged(alice.Id, goal, First.AddSeconds(2), [topic, other], []));

        var (asked, attempt) = await PostAsync(alice, "/attempts", new { topicId = topic });
        Assert.Equal(HttpStatusCode.Created, asked);
        Assert.Contains(attempt!.Value.GetProperty("questionId").GetGuid(), questions);
    }

    // The state of the message is newer, the same or outdated, and it comes twice.
    [Theory]
    [InlineData(1)]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task DeletedTopic_TakesItsQuestionsAndAttempts_AlsoInAnOutdatedState(int seconds)
    {
        var alice = User.New("alice");
        var bob = User.New("bob");
        var goal = Guid.NewGuid();
        var (gone, kept, bobs) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await DeliverAsync(new TopicsChanged(alice.Id, goal, First, [gone, kept], []));
        await DeliverAsync(new TopicsChanged(bob.Id, goal, First, [bobs], []));
        var goneQuestions = await AddQuestionsAsync(alice, gone);
        var keptQuestions = await AddQuestionsAsync(alice, kept);
        var bobsQuestions = await AddQuestionsAsync(bob, bobs);
        await AnswerAsync(alice, gone);
        await AnswerAsync(alice, kept);
        Assert.Equal(HttpStatusCode.Created, (await PostAsync(alice, "/attempts", new { topicId = gone })).Status);

        var deletion = new TopicsChanged(alice.Id, goal, First.AddSeconds(seconds), [kept], [], DeletedTopics: [new(gone, false)]);
        await DeliverAsync(deletion);
        await DeliverAsync(deletion);

        Assert.Equal(0, QuestionsOf(gone));
        Assert.Equal(0, AttemptsOn(goneQuestions));
        Assert.Equal(HttpStatusCode.NotFound, (await PostAsync(alice, "/attempts", new { topicId = gone })).Status);
        Assert.Equal(keptQuestions.Count, QuestionsOf(kept));
        Assert.Equal(1, AttemptsOn(keptQuestions));
        Assert.Equal(bobsQuestions.Count, QuestionsOf(bobs));
    }

    // Someone else's topic id in a deletion deletes nothing.
    [Fact]
    public async Task DeletedTopic_OfAnotherUser_StaysTheirs()
    {
        var (alice, bob) = (User.New("alice"), User.New("bob"));
        var topic = Guid.NewGuid();
        await DeliverAsync(new TopicsChanged(bob.Id, Guid.NewGuid(), First, [topic], []));
        var questions = await AddQuestionsAsync(bob, topic);
        await AnswerAsync(bob, topic);

        await DeliverAsync(new TopicsChanged(alice.Id, Guid.NewGuid(), First, [], [], DeletedTopics: [new(topic, true)]));

        Assert.Equal(questions.Count, QuestionsOf(topic));
        Assert.Equal(1, AttemptsOn(questions));
        Assert.Equal(HttpStatusCode.Created, (await PostAsync(bob, "/attempts", new { topicId = topic })).Status);
    }

    // #541 sends a deleted learning goal like this. Another goal of the user keeps everything.
    [Fact]
    public async Task DeletedLearningGoal_LeavesNoQuestionOrAttempt_OtherGoalsStay()
    {
        var alice = User.New("alice");
        var (goal, other) = (Guid.NewGuid(), Guid.NewGuid());
        var (first, hidden, stays) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await DeliverAsync(new TopicsChanged(alice.Id, goal, First, [first, hidden], []));
        await DeliverAsync(new TopicsChanged(alice.Id, other, First, [stays], []));
        var questions = await AddQuestionsAsync(alice, first);
        questions.AddRange(await AddQuestionsAsync(alice, hidden));
        var kept = await AddQuestionsAsync(alice, stays);
        await AnswerAsync(alice, first);
        await AnswerAsync(alice, hidden);
        await AnswerAsync(alice, stays);
        await DeliverAsync(new TopicsChanged(alice.Id, goal, First.AddSeconds(1), [first], [hidden]));

        await DeliverAsync(new TopicsChanged(alice.Id, goal, First.AddSeconds(2), [], [], DeletedTopics: [new(first, false), new(hidden, false)]));

        Assert.Equal((0, 0), (QuestionsOf(first), QuestionsOf(hidden)));
        Assert.Equal(0, AttemptsOn(questions));
        Assert.Equal([stays], Query(db => db.KnownTopics.IgnoreQueryFilters().Where(topic => topic.OwnerId == alice.Id).Select(topic => topic.TopicId).ToList()));
        Assert.Equal((kept.Count, 1), (QuestionsOf(stays), AttemptsOn(kept)));
    }

    // Missing without being named as deleted: hidden, moved or an incomplete state. Nothing is lost.
    [Fact]
    public async Task TopicMissingFromTheState_AsksNothing_AndKeepsItsQuestions()
    {
        var alice = User.New("alice");
        var goal = Guid.NewGuid();
        var topic = Guid.NewGuid();
        await DeliverAsync(new TopicsChanged(alice.Id, goal, First, [topic], []));
        var questions = await AddQuestionsAsync(alice, topic);
        await AnswerAsync(alice, topic);

        await DeliverAsync(new TopicsChanged(alice.Id, goal, First.AddSeconds(1), [], []));

        Assert.Equal((questions.Count, 1), (QuestionsOf(topic), AttemptsOn(questions)));
        Assert.Equal(HttpStatusCode.NotFound, (await PostAsync(alice, "/attempts", new { topicId = topic })).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await PostAsync(alice, "/check-questions", new { topicId = topic })).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await PostAsync(alice, "/quizzes", new { topicId = topic, blockId = Guid.NewGuid(), size = 3 })).Status);
    }

    // The old goal's state may come before the new goal's, in between the topic belongs to none.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MovedTopic_KeepsItsQuestionsAndAttempts(bool oldGoalFirst)
    {
        var alice = User.New("alice");
        var (from, to) = (Guid.NewGuid(), Guid.NewGuid());
        var topic = Guid.NewGuid();
        await DeliverAsync(new TopicsChanged(alice.Id, from, First, [topic], []));
        var questions = await AddQuestionsAsync(alice, topic);
        await AnswerAsync(alice, topic);
        var left = new TopicsChanged(alice.Id, from, First.AddSeconds(1), [], []);
        var arrived = new TopicsChanged(alice.Id, to, First.AddSeconds(1), [topic], []);

        await DeliverAsync(oldGoalFirst ? left : arrived);
        await DeliverAsync(oldGoalFirst ? arrived : left);

        Assert.Equal((questions.Count, 1), (QuestionsOf(topic), AttemptsOn(questions)));
        Assert.Equal(HttpStatusCode.Created, (await PostAsync(alice, "/attempts", new { topicId = topic })).Status);
    }

    private async Task AnswerAsync(User user, Guid topicId)
    {
        var (_, attempt) = await PostAsync(user, "/attempts", new { topicId });
        var id = attempt!.Value.GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.OK, (await PostAsync(user, $"/attempts/{id}/answer", new { option = 1, responseTimeMs = 0 })).Status);
    }

    // Single choice questions of a known topic, the right option is 1.
    private async Task<List<Guid>> AddQuestionsAsync(User user, Guid topicId)
    {
        using var scope = service.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AssessmentDbContext>();
        var ids = Enumerable.Range(0, 5).Select(_ => Guid.NewGuid()).ToList();
        foreach (var (id, index) in ids.Select((id, index) => (id, index)))
        {
            db.Questions.Add(Question.Create(
                id, user.Id, topicId, Guid.NewGuid(), 0, Guid.NewGuid(), $"Frage {index}", ["3", "4"], 1, "Zwei und zwei ist vier.", 1,
                "simulated", "questions-1", Seed.Now));
        }

        await db.SaveChangesAsync(Cancel);
        return ids;
    }

    private int QuestionsOf(Guid topicId) =>
        Query(db => db.Questions.IgnoreQueryFilters().Count(question => question.TopicId == topicId));

    private int AttemptsOn(List<Guid> questionIds) =>
        Query(db => db.Attempts.IgnoreQueryFilters().Count(attempt => questionIds.Contains(attempt.QuestionId)));

    private async Task<(HttpStatusCode Status, JsonElement? Body)> PostAsync(User user, string path, object body)
    {
        using var client = service.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", user.Token);
        using var response = await client.PostAsJsonAsync(path, body, Cancel);
        return response.IsSuccessStatusCode
            ? (response.StatusCode, await response.Content.ReadFromJsonAsync<JsonElement>(Cancel))
            : (response.StatusCode, null);
    }

    private async Task DeliverAsync(TopicsChanged changed)
    {
        var messageId = Guid.NewGuid();
        var payload = JsonSerializer.Serialize(changed, JsonSerializerOptions.Web);
        await Broker.PublishAsync(new OutgoingMessage(EventRoute.For(typeof(TopicsChanged)).Subject, messageId, payload, null), Cancel);
        var deadline = DateTime.UtcNow + Timeout;
        while (Query(db => db.Set<InboxMessage>().Count(entry => entry.MessageId == messageId && entry.Consumer == Consumer)) == 0)
        {
            Assert.True(DateTime.UtcNow < deadline, "The state was not handled.");
            await Task.Delay(100, Cancel);
        }
    }

    private T Query<T>(Func<AssessmentDbContext, T> query)
    {
        using var scope = service.Services.CreateScope();
        return query(scope.ServiceProvider.GetRequiredService<AssessmentDbContext>());
    }

    private sealed record User(string Id, string Token)
    {
        public static User New(string name)
        {
            var id = $"{name}-{Guid.NewGuid():N}";
            return new(id, TestTokens.Create(id));
        }
    }
}