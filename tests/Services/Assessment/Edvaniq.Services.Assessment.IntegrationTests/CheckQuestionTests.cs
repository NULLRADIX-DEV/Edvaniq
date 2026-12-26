using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

using Edvaniq.BuildingBlocks.Messaging;
using Edvaniq.Services.Assessment.Contracts;
using Edvaniq.Services.Assessment.Domain;
using Edvaniq.Services.Assessment.Infrastructure;
using Edvaniq.Testing;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Services.Assessment.IntegrationTests;

// The check questions of the learning unit "Neues Thema": two or three of the topic's questions, the easy ones first,
// only the user's, and a status instead of an error while the pool isn't there.
public sealed class CheckQuestionTests(ServiceFactory service) : IClassFixture<ServiceFactory>
{
    private static readonly string Subject = EventRoute.For(typeof(AnswerRecorded)).Subject;

    [Fact]
    public async Task FromAMixedPool_ThreeComeEasiestFirst_WithoutSolution()
    {
        var alice = User.New("alice");
        var topicId = await AddTopicAsync(alice, 3, 2, 1, 3, 1, 2);

        var check = await CheckAsync(alice, topicId);

        Assert.Equal((topicId, "ready"), (check.GetProperty("topicId").GetGuid(), check.GetProperty("status").GetString()));
        var questions = check.GetProperty("questions").EnumerateArray().ToList();
        Assert.Equal([1, 1, 2], questions.Select(question => question.GetProperty("difficulty").GetInt32()));
        Assert.Equal(3, questions.Select(question => question.GetProperty("questionId").GetGuid()).Distinct().Count());
        Assert.All(questions, question => Assert.Equal(
            ["aiGenerated", "answered", "correct", "difficulty", "id", "options", "questionId", "source", "text", "topicId", "type"],
            question.EnumerateObject().Select(property => property.Name).Order()));
        Assert.All(questions, question => Assert.False(Stored(question.GetProperty("id").GetGuid()).Answered));
        Assert.All(questions, question => Assert.Equal(
            ["documentId", "model", "promptVersion", "sectionId"],
            question.GetProperty("source").EnumerateObject().Select(property => property.Name).Order()));
    }

    [Fact]
    public async Task ExactlyTwoQuestions_BothCome()
    {
        var alice = User.New("alice");
        var topicId = await AddTopicAsync(alice, 2, 1);

        var check = await CheckAsync(alice, topicId);

        Assert.Equal("ready", check.GetProperty("status").GetString());
        Assert.Equal([1, 2], check.GetProperty("questions").EnumerateArray().Select(question => question.GetProperty("difficulty").GetInt32()));
    }

    // Each check question is answered like any attempt: once, with exactly one learning record.
    [Fact]
    public async Task EachAnswer_IsOneLearningRecord()
    {
        var alice = User.New("alice");
        var topicId = await AddTopicAsync(alice, 1, 1, 1);
        var ids = (await CheckAsync(alice, topicId)).GetProperty("questions").EnumerateArray()
            .Select(question => question.GetProperty("id").GetGuid())
            .ToList();
        using var client = ClientFor(alice);

        foreach (var (id, body) in ids.Zip(new object[] { new { option = 1, responseTimeMs = 0 }, new { option = 0, responseTimeMs = 0 }, new { showSolution = true, responseTimeMs = 0 } }))
        {
            using var first = await client.PostAsJsonAsync($"/attempts/{id}/answer", body, TestContext.Current.CancellationToken);
            using var again = await client.PostAsJsonAsync($"/attempts/{id}/answer", body, TestContext.Current.CancellationToken);
            Assert.Equal((HttpStatusCode.OK, HttpStatusCode.OK), (first.StatusCode, again.StatusCode));
        }

        Assert.Equal([true, false, false], ids.Select(id => Assert.Single(Records(id)).Correct));
    }

    // The session of the unit goes with each answer, so LearningEngine counts the check questions once it introduced
    // the topic. Without one, the answer has none, like a quiz answer.
    [Fact]
    public async Task WithASession_EachAnswerCarriesIt()
    {
        var alice = User.New("alice");
        var topicId = await AddTopicAsync(alice, 1, 1, 1);
        var session = Guid.NewGuid();

        var inSession = await AnswerAllAsync(alice, await CheckAsync(alice, topicId, session));
        var without = await AnswerAllAsync(alice, await CheckAsync(alice, topicId));

        Assert.All(inSession, id => Assert.Equal(session, Stored(id).SessionId));
        Assert.All(inSession, id => Assert.Equal(session, Assert.Single(Records(id)).SessionId));
        Assert.All(without, id => Assert.Null(Assert.Single(Records(id)).SessionId));
    }

    // Assessment can't tell whose session an id is. Bob passing Alice's still only gives learning records of Bob's own,
    // on his topic, and leaves Alice's alone.
    [Fact]
    public async Task SomeoneElsesSession_OnlyGoesWithTheUsersOwnAnswers()
    {
        var (alice, bob) = (User.New("alice"), User.New("bob"));
        var aliceTopic = await AddTopicAsync(alice, 1, 1);
        var bobTopic = await AddTopicAsync(bob, 1, 1);
        var session = Guid.NewGuid();
        var aliceAnswers = await AnswerAllAsync(alice, await CheckAsync(alice, aliceTopic, session));

        var bobAnswers = await AnswerAllAsync(bob, await CheckAsync(bob, bobTopic, session));

        Assert.All(bobAnswers, id => Assert.Equal((bob.Id, bobTopic, session), Single(id)));
        Assert.All(aliceAnswers, id => Assert.Equal((alice.Id, aliceTopic, session), Single(id)));
        Assert.Equal(2, Records().Count(record => record.UserId == alice.Id));

        (string, Guid, Guid?) Single(Guid id)
        {
            var record = Assert.Single(Records(id));
            return (record.UserId, record.TopicId, record.SessionId);
        }
    }

    // The questions come some time after the topic: a known topic without enough of them says so, nothing is asked.
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task PoolNotThereYet_IsAStatus_NotAnError(int count)
    {
        var alice = User.New("alice");
        var topicId = await AddTopicAsync(alice, [.. Enumerable.Repeat(1, count)]);
        await service.AddQuestionAsync(alice.Id);

        var check = await CheckAsync(alice, topicId);

        Assert.Equal("notReady", check.GetProperty("status").GetString());
        Assert.Empty(check.GetProperty("questions").EnumerateArray());
        Assert.Equal(count, Query(db => db.Questions.IgnoreQueryFilters().Count(question => question.OwnerId == alice.Id && question.TopicId == topicId)));
        Assert.Equal(0, Query(db => db.Attempts.IgnoreQueryFilters().Count(attempt => attempt.OwnerId == alice.Id)));
    }

    // Bob gets nothing of Alice's topic, and Alice only her own questions, even with Bob's under the same topic id.
    [Fact]
    public async Task OnlyTheUsersQuestions()
    {
        var alice = User.New("alice");
        var bob = User.New("bob");
        var topicId = await AddTopicAsync(alice, 2, 2, 2);
        await AddQuestionsAsync(bob, topicId, 1, 1, 1);

        using var client = ClientFor(bob);
        using var foreign = await client.PostAsJsonAsync("/check-questions", new { topicId }, TestContext.Current.CancellationToken);
        var check = await CheckAsync(alice, topicId);

        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        var asked = check.GetProperty("questions").EnumerateArray().Select(question => question.GetProperty("questionId").GetGuid()).ToList();
        Assert.Equal(3, asked.Count);
        Assert.All(asked, id => Assert.Equal(alice.Id, Query(db => db.Questions.IgnoreQueryFilters().Single(question => question.Id == id).OwnerId)));
    }

    [Fact]
    public async Task UnknownTopic_IsNotFound()
    {
        using var client = ClientFor(User.New("alice"));

        using var response = await client.PostAsJsonAsync("/check-questions", new { topicId = Guid.NewGuid() }, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task WithoutATopic_IsRejected()
    {
        using var client = ClientFor(User.New("alice"));

        using var response = await client.PostAsJsonAsync("/check-questions", new { }, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    // #1164: a reload in the same session goes on with the same questions, the answered ones marked
    [Fact]
    public async Task SameSession_BringsTheSameQuestions_WithTheAnsweredOnesMarked()
    {
        var alice = User.New("alice");
        var topicId = await AddTopicAsync(alice, 1, 1, 2, 3, 3);
        var session = Guid.NewGuid();
        var first = await CheckAsync(alice, topicId, session);
        await AnswerAsync(alice, Ids(first)[0], option: 1);
        await AnswerAsync(alice, Ids(first)[1], option: 0);

        var again = await CheckAsync(alice, topicId, session);

        Assert.Equal("ready", Status(again));
        Assert.Equal(Shown(first), Shown(again));
        Assert.Equal([(true, true), (true, false), (false, null)], Marks(again));
        Assert.Equal(3, AttemptsOf(alice));
    }

    [Fact]
    public async Task AnsweredBeforeTheReload_IsRecordedOnce_WhenSentAgain()
    {
        var alice = User.New("alice");
        var topicId = await AddTopicAsync(alice, 1, 1);
        var session = Guid.NewGuid();
        await AnswerAllAsync(alice, await CheckAsync(alice, topicId, session));

        var again = await CheckAsync(alice, topicId, session);
        var ids = await AnswerAllAsync(alice, again);

        Assert.Equal([(true, true), (true, true)], Marks(again));
        Assert.All(ids, id => Assert.Single(Records(id)));
        Assert.Equal(2, Records().Count(record => record.UserId == alice.Id));
    }

    [Fact]
    public async Task AnotherSession_GetsItsOwnQuestions()
    {
        var alice = User.New("alice");
        var topicId = await AddTopicAsync(alice, 1, 1, 1);
        var first = await CheckAsync(alice, topicId, Guid.NewGuid());
        await AnswerAllAsync(alice, first);

        var second = await CheckAsync(alice, topicId, Guid.NewGuid());

        Assert.Empty(Ids(first).Intersect(Ids(second)));
        Assert.All(Marks(second), mark => Assert.Equal((false, null), mark));
    }

    // Alice's session id brings Bob nothing of hers, not on his topic and not on hers
    [Fact]
    public async Task SomeoneElsesSession_BringsNoneOfTheirQuestions()
    {
        var (alice, bob) = (User.New("alice"), User.New("bob"));
        var aliceTopic = await AddTopicAsync(alice, 1, 1);
        var bobTopic = await AddTopicAsync(bob, 1, 1);
        var session = Guid.NewGuid();
        var alices = await CheckAsync(alice, aliceTopic, session);

        using var client = ClientFor(bob);
        using var foreign = await client.PostAsJsonAsync(
            "/check-questions", new { topicId = aliceTopic, sessionId = session, startedOnly = true }, TestContext.Current.CancellationToken);
        var looked = await CheckAsync(bob, bobTopic, session, startedOnly: true);
        var bobs = await CheckAsync(bob, bobTopic, session);

        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        Assert.Equal("notStarted", Status(looked));
        Assert.Empty(Ids(alices).Intersect(Ids(bobs)));
        Assert.All(Ids(bobs), id => Assert.Equal(bob.Id, Stored(id).OwnerId));
    }

    // Every answer is compared whole: one set, the same questions in the same order for all
    [Theory]
    [InlineData(2)]
    [InlineData(8)]
    public async Task CallsAtTheSameTime_LeaveOneSet(int calls)
    {
        var alice = User.New("alice");
        var topicId = await AddTopicAsync(alice, 1, 1, 1, 1, 1, 1, 1, 1);
        for (var round = 0; round < 10; round++)
        {
            var session = Guid.NewGuid();

            var checks = await Task.WhenAll(Enumerable.Range(0, calls).Select(_ => CheckAsync(alice, topicId, session)));

            Assert.All(checks, check => Assert.Equal("ready", Status(check)));
            Assert.All(checks, check => Assert.Equal(Shown(checks[0]), Shown(check)));
            Assert.Equal(3, Query(db => db.Attempts.IgnoreQueryFilters().Count(attempt => attempt.SessionId == session)));
        }
    }

    [Fact]
    public async Task StartedOnly_MakesNothing_AndFindsWhatIsThere()
    {
        var alice = User.New("alice");
        var topicId = await AddTopicAsync(alice, 1, 1, 1);
        var session = Guid.NewGuid();

        var before = await CheckAsync(alice, topicId, session, startedOnly: true);
        Assert.Equal("notStarted", Status(before));
        Assert.Empty(Ids(before));
        Assert.Equal(0, AttemptsOf(alice));

        var made = await CheckAsync(alice, topicId, session);
        Assert.Equal(Shown(made), Shown(await CheckAsync(alice, topicId, session, startedOnly: true)));
    }

    // A client from before #1164 sends neither field
    [Fact]
    public async Task WithoutSessionAndStartedOnly_EachCallIsANewSet()
    {
        var alice = User.New("alice");
        var topicId = await AddTopicAsync(alice, 1, 1);
        using var client = ClientFor(alice);

        for (var i = 0; i < 2; i++)
        {
            using var response = await client.PostAsJsonAsync("/check-questions", new { topicId }, TestContext.Current.CancellationToken);
            Assert.Equal("ready", Status(await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken)));
        }

        Assert.Equal(4, AttemptsOf(alice));
    }

    // Rows from before the migration have no position and never come back as a set
    [Fact]
    public async Task AttemptsWithoutAPosition_AreNoSet()
    {
        var alice = User.New("alice");
        var topicId = await AddTopicAsync(alice, 1, 1);
        var session = Guid.NewGuid();
        await ChangeAsync(db =>
        {
            foreach (var question in db.Questions.IgnoreQueryFilters().Where(question => question.TopicId == topicId).ToList())
            {
                db.Attempts.Add(Attempt.Ask(question, topicId, Seed.Now, session));
            }
        });

        Assert.Equal("notStarted", Status(await CheckAsync(alice, topicId, session, startedOnly: true)));
        Assert.Equal("ready", Status(await CheckAsync(alice, topicId, session)));
        Assert.Equal(4, AttemptsOf(alice));
    }

    [Fact]
    public async Task FlaggedMeanwhile_AnOpenOneGoes_AnAnsweredOneStays()
    {
        var alice = User.New("alice");
        var topicId = await AddTopicAsync(alice, 1, 1, 1, 1);
        var session = Guid.NewGuid();
        var first = await CheckAsync(alice, topicId, session);
        await AnswerAsync(alice, Ids(first)[0], option: 1);
        await FlagAsync(QuestionIds(first)[0], QuestionIds(first)[1]);

        var again = await CheckAsync(alice, topicId, session);

        Assert.Equal([Ids(first)[0], Ids(first)[2]], Ids(again));
        Assert.Equal([(true, true), (false, null)], Marks(again));
    }

    [Fact]
    public async Task AllFlaggedWhileOpen_IsNotReady_AndMakesNoNewSet()
    {
        var alice = User.New("alice");
        var topicId = await AddTopicAsync(alice, 1, 1, 1, 1, 1, 1);
        var session = Guid.NewGuid();
        await FlagAsync([.. QuestionIds(await CheckAsync(alice, topicId, session))]);

        var again = await CheckAsync(alice, topicId, session);

        Assert.Equal("notReady", Status(again));
        Assert.Empty(Ids(again));
        Assert.Equal(3, AttemptsOf(alice));
    }

    private async Task FlagAsync(params Guid[] questionIds) =>
        await ChangeAsync(db =>
        {
            foreach (var question in db.Questions.IgnoreQueryFilters().Where(question => questionIds.Contains(question.Id)).ToList())
            {
                question.Flag(Seed.Now);
            }
        });

    private async Task ChangeAsync(Action<AssessmentDbContext> change)
    {
        using var scope = service.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AssessmentDbContext>();
        change(db);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private int AttemptsOf(User user) => Query(db => db.Attempts.IgnoreQueryFilters().Count(attempt => attempt.OwnerId == user.Id));

    private static string? Status(JsonElement check) => check.GetProperty("status").GetString();

    private static List<Guid> Ids(JsonElement check) => [.. check.GetProperty("questions").EnumerateArray().Select(question => question.GetProperty("id").GetGuid())];

    private static List<Guid> QuestionIds(JsonElement check) =>
        [.. check.GetProperty("questions").EnumerateArray().Select(question => question.GetProperty("questionId").GetGuid())];

    private static List<(bool, bool?)> Marks(JsonElement check) =>
        [.. check.GetProperty("questions").EnumerateArray().Select(question => (
            question.GetProperty("answered").GetBoolean(),
            question.GetProperty("correct") is { ValueKind: not JsonValueKind.Null } correct ? correct.GetBoolean() : (bool?)null))];

    // Everything but the marks, in order
    private static List<string> Shown(JsonElement check) =>
        [.. check.GetProperty("questions").EnumerateArray().Select(question => string.Join('|', question.EnumerateObject()
            .Where(property => property.Name is not ("answered" or "correct"))
            .Select(property => property.Value.GetRawText())))];

    private sealed record User(string Id, string Token)
    {
        public static User New(string name)
        {
            var id = $"{name}-{Guid.NewGuid():N}";
            return new(id, TestTokens.Create(id));
        }
    }

    // A topic of the user known from TopicsChanged, with a question of each given difficulty.
    private async Task<Guid> AddTopicAsync(User user, params int[] difficulties)
    {
        var topicId = Guid.NewGuid();
        await service.AddKnownTopicAsync(user.Id, topicId);
        await AddQuestionsAsync(user, topicId, difficulties);
        return topicId;
    }

    private async Task AddQuestionsAsync(User user, Guid topicId, params int[] difficulties)
    {
        using var scope = service.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AssessmentDbContext>();
        foreach (var difficulty in difficulties)
        {
            db.Questions.Add(Question.Create(
                Guid.NewGuid(), user.Id, topicId, Guid.NewGuid(), 0, Guid.NewGuid(), "Was ist 2 + 2?", ["3", "4"], 1, "Zwei und zwei ist vier.",
                difficulty, "simulated", "questions-1", Seed.Now));
        }

        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private HttpClient ClientFor(User user)
    {
        var client = service.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", user.Token);
        return client;
    }

    private async Task<JsonElement> CheckAsync(User user, Guid topicId, Guid? sessionId = null, bool startedOnly = false)
    {
        using var client = ClientFor(user);
        using var response = await client.PostAsJsonAsync("/check-questions", new { topicId, sessionId, startedOnly }, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
    }

    private async Task<List<Guid>> AnswerAllAsync(User user, JsonElement check)
    {
        var ids = check.GetProperty("questions").EnumerateArray().Select(question => question.GetProperty("id").GetGuid()).ToList();
        using var client = ClientFor(user);
        foreach (var id in ids)
        {
            using var response = await client.PostAsJsonAsync($"/attempts/{id}/answer", new { option = 1, responseTimeMs = 0 }, TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        return ids;
    }

    private async Task AnswerAsync(User user, Guid id, int option)
    {
        using var client = ClientFor(user);
        using var response = await client.PostAsJsonAsync($"/attempts/{id}/answer", new { option, responseTimeMs = 0 }, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private Attempt Stored(Guid attemptId) =>
        Query(db => db.Attempts.IgnoreQueryFilters().AsNoTracking().Single(attempt => attempt.Id == attemptId));

    private List<AnswerRecorded> Records(Guid answerId) => [.. Records().Where(record => record.AnswerId == answerId)];

    private List<AnswerRecorded> Records() =>
        [.. Query(db => db.Set<OutboxMessage>().AsNoTracking().Where(message => message.Subject == Subject).Select(message => message.Payload).ToList())
            .Select(payload => JsonSerializer.Deserialize<AnswerRecorded>(payload, JsonSerializerOptions.Web)!)];

    private T Query<T>(Func<AssessmentDbContext, T> query)
    {
        using var scope = service.Services.CreateScope();
        return query(scope.ServiceProvider.GetRequiredService<AssessmentDbContext>());
    }
}