using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

using Edvaniq.BuildingBlocks.Messaging;
using Edvaniq.Services.Assessment.Contracts;
using Edvaniq.Services.Assessment.Domain;
using Edvaniq.Services.Assessment.Infrastructure;
using Edvaniq.Testing;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Services.Assessment.IntegrationTests;

// #472: a flag pauses the user's question at once and sends ItemFlagged once
public sealed class FlagTests(ServiceFactory service) : IClassFixture<ServiceFactory>
{
    private static readonly string Subject = EventRoute.For(typeof(ItemFlagged)).Subject;

    [Fact]
    public async Task Flag_PausesTheQuestion_AndSendsItemFlagged()
    {
        var alice = User.New("alice");
        var (topicId, question) = await AddTopicAsync(alice);

        Assert.Equal(HttpStatusCode.NoContent, await FlagAsync(alice, question.Id));

        var flaggedAt = Stored(question.Id).FlaggedAt;
        Assert.NotNull(flaggedAt);
        var sent = Assert.Single(Sent(question.Id));
        Assert.Equal((alice.Id, question.Id, topicId), (sent.UserId, sent.ItemId, sent.TopicId));

        // The column keeps microseconds, the event the full ticks.
        Assert.Equal(flaggedAt.Value, sent.FlaggedAt, TimeSpan.FromMilliseconds(1));
    }

    [Fact]
    public async Task SecondFlag_ChangesNothing_AndSendsNothing()
    {
        var alice = User.New("alice");
        var (_, question) = await AddTopicAsync(alice);
        Assert.Equal(HttpStatusCode.NoContent, await FlagAsync(alice, question.Id));
        var first = Stored(question.Id).FlaggedAt;

        Assert.Equal(HttpStatusCode.NoContent, await FlagAsync(alice, question.Id));

        Assert.Equal(first, Stored(question.Id).FlaggedAt);
        Assert.Single(Sent(question.Id));
    }

    // #477: the reason is optional and stays here, the event has no field for it.
    [Theory]
    [InlineData("{\"reason\":\"wrong\"}", ReportReason.Wrong)]
    [InlineData("{\"reason\":\"inappropriate\"}", ReportReason.Inappropriate)]
    [InlineData("{\"reason\":null}", null)]
    [InlineData("{}", null)]
    public async Task Reason_IsStored_AndASecondFlagKeepsIt(string body, ReportReason? expected)
    {
        var alice = User.New("alice");
        var (_, question) = await AddTopicAsync(alice);

        Assert.Equal(HttpStatusCode.NoContent, await FlagAsync(alice, question.Id, body));
        Assert.Equal(HttpStatusCode.NoContent, await FlagAsync(alice, question.Id, "{\"reason\":\"wrong\"}"));

        Assert.Equal(expected, Stored(question.Id).ReportReason);
        Assert.Single(Sent(question.Id));
    }

    [Theory]
    [InlineData("spam")]
    [InlineData("0")]
    [InlineData("Wrong")]
    [InlineData("")]
    public async Task UnknownReason_IsInvalid_AndFlagsNothing(string reason)
    {
        var alice = User.New("alice");
        var (_, question) = await AddTopicAsync(alice);

        Assert.Equal(HttpStatusCode.BadRequest, await FlagAsync(alice, question.Id, JsonSerializer.Serialize(new { reason })));

        Assert.Null(Stored(question.Id).FlaggedAt);
        Assert.Empty(Sent(question.Id));
    }

    [Fact]
    public async Task FlagsAtOnce_SendOneEvent()
    {
        var alice = User.New("alice");
        var (_, question) = await AddTopicAsync(alice);

        var statuses = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => FlagAsync(alice, question.Id)));

        Assert.All(statuses, status => Assert.Equal(HttpStatusCode.NoContent, status));
        Assert.Single(Sent(question.Id));
    }

    // Demo questions too get their own id and owner per user, Bob never sees Alice's
    [Fact]
    public async Task SomeoneElsesQuestion_LooksLikeNone_AndStaysUnflagged()
    {
        var alice = User.New("alice");
        var (_, question) = await AddTopicAsync(alice);

        Assert.Equal(HttpStatusCode.NotFound, await FlagAsync(User.New("bob"), question.Id));
        Assert.Equal(HttpStatusCode.NotFound, await FlagAsync(alice, Guid.NewGuid()));

        Assert.Null(Stored(question.Id).FlaggedAt);
        Assert.Empty(Sent(question.Id));
    }

    // An attempt asked before the flag stays answerable, LearningEngine drops its record
    [Fact]
    public async Task OpenAttempt_OfAFlaggedQuestion_CanStillBeAnswered()
    {
        var alice = User.New("alice");
        var (topicId, question) = await AddTopicAsync(alice);
        using var client = ClientFor(alice);
        using var asked = await client.PostAsJsonAsync("/attempts", new { topicId }, TestContext.Current.CancellationToken);
        var attemptId = (await asked.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken)).GetProperty("id").GetGuid();
        await FlagAsync(alice, question.Id);

        using var answered = await client.PostAsJsonAsync(
            $"/attempts/{attemptId}/answer", new { option = 1, responseTimeMs = 0 }, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, answered.StatusCode);
    }

    // Taken up again, a block's quiz drops questions flagged since unless answered
    [Fact]
    public async Task BlockQuiz_TakenUpAgain_LeavesOutFlaggedOpenQuestions()
    {
        var alice = User.New("alice");
        var topicId = Guid.NewGuid();
        await service.AddKnownTopicAsync(alice.Id, topicId);
        for (var i = 0; i < 3; i++)
        {
            await AddQuestionAsync(alice, topicId);
        }

        var block = Guid.NewGuid();
        var quiz = await OpenAsync(alice, topicId, block);
        var (answered, open) = (quiz[0], quiz[1]);
        using var client = ClientFor(alice);
        using var answer = await client.PostAsJsonAsync(
            $"/attempts/{answered.Attempt}/answer", new { option = 1, responseTimeMs = 0 }, TestContext.Current.CancellationToken);
        await FlagAsync(alice, answered.Question);
        await FlagAsync(alice, open.Question);

        var again = await OpenAsync(alice, topicId, block);

        Assert.Equal([quiz[0].Attempt, quiz[2].Attempt], again.Select(entry => entry.Attempt));
    }

    [Fact]
    public async Task SingleQuestion_NeverAsksAFlaggedOne()
    {
        var alice = User.New("alice");
        var (topicId, questions) = await AddFlaggedTopicAsync(alice, count: 2);
        using var client = ClientFor(alice);

        var asked = new List<Guid>();
        for (var i = 0; i < 6; i++)
        {
            using var response = await client.PostAsJsonAsync("/attempts", new { topicId }, TestContext.Current.CancellationToken);
            asked.Add((await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken)).GetProperty("questionId").GetGuid());
        }

        Assert.All(asked, id => Assert.Equal(questions[1].Id, id));
    }

    [Fact]
    public async Task NewBlockQuiz_LeavesOutAFlaggedQuestion()
    {
        var alice = User.New("alice");
        var (topicId, questions) = await AddFlaggedTopicAsync(alice, count: 3);

        var quiz = await OpenAsync(alice, topicId, Guid.NewGuid());

        Assert.Equal(questions.Skip(1).Select(question => question.Id).Order(), quiz.Select(entry => entry.Question).Order());
    }

    [Fact]
    public async Task WeaknessQuiz_LeavesOutAFlaggedQuestion()
    {
        var alice = User.New("alice");
        var (topicId, questions) = await AddFlaggedTopicAsync(alice, count: 2);
        service.LearningEngine.Weaknesses(alice.Token, topicId);
        using var client = ClientFor(alice);

        using var response = await client.PostAsJsonAsync(
            "/quizzes/weaknesses", new { learningGoalId = Guid.NewGuid(), size = 3 }, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal([questions[1].Id], QuestionIds(await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken)));
    }

    [Fact]
    public async Task CheckQuestions_LeaveOutAFlaggedQuestion()
    {
        var alice = User.New("alice");
        var (topicId, questions) = await AddFlaggedTopicAsync(alice, count: 3);
        using var client = ClientFor(alice);

        using var response = await client.PostAsJsonAsync("/check-questions", new { topicId }, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(
            questions.Skip(1).Select(question => question.Id).Order(),
            QuestionIds(await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken)).Order());
    }

    [Fact]
    public async Task Mistakes_LeaveOutAFlaggedQuestion()
    {
        var alice = User.New("alice");
        var goal = Guid.NewGuid();
        var (topicId, questions) = await AddFlaggedTopicAsync(alice, count: 2, goal, answerWrong: true);
        using var client = ClientFor(alice);

        using var response = await client.GetAsync($"/answers/mistakes?learningGoalId={goal}", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal([questions[1].Id], QuestionIds(await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken)));
    }

    // Content tops a pool up by its own count, a flagged question here never asks for more.
    [Fact]
    public async Task QuestionPool_CountsNoFlaggedQuestion()
    {
        var alice = User.New("alice");
        var goal = Guid.NewGuid();
        var (topicId, _) = await AddFlaggedTopicAsync(alice, count: 3, goal);
        using var client = ClientFor(alice);

        using var one = await client.GetAsync($"/question-pools/{topicId}", TestContext.Current.CancellationToken);
        using var all = await client.GetAsync($"/question-pools?learningGoalId={goal}", TestContext.Current.CancellationToken);

        var pool = await one.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        var listed = (await all.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken)).GetProperty("topics").EnumerateArray().Single();
        Assert.Equal((2, 2), (pool.GetProperty("questions").GetInt32(), listed.GetProperty("questions").GetInt32()));
    }

    private static List<Guid> QuestionIds(JsonElement body) =>
        [.. body.GetProperty("questions").EnumerateArray().Select(entry => entry.GetProperty("questionId").GetGuid())];

    // A shown topic with count questions, the first one flagged through the API.
    private async Task<(Guid TopicId, List<Question> Questions)> AddFlaggedTopicAsync(
        User user, int count, Guid? goal = null, bool answerWrong = false)
    {
        var topicId = Guid.NewGuid();
        using (var scope = service.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AssessmentDbContext>();
            db.KnownTopics.Add(KnownTopic.Create(user.Id, topicId, goal ?? Guid.Empty, hidden: false));
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        var questions = new List<Question>();
        for (var i = 0; i < count; i++)
        {
            questions.Add(await AddQuestionAsync(user, topicId));
        }

        if (answerWrong)
        {
            using var scope = service.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AssessmentDbContext>();
            foreach (var question in questions)
            {
                var attempt = Attempt.Ask(question, topicId, Seed.Now);
                attempt.Answer(question, 0, 0, Seed.Now.AddMinutes(1));
                db.Attempts.Add(attempt);
            }

            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        Assert.Equal(HttpStatusCode.NoContent, await FlagAsync(user, questions[0].Id));
        return (topicId, questions);
    }

    private async Task<HttpStatusCode> FlagAsync(User user, Guid questionId, string? body = null)
    {
        using var client = ClientFor(user);
        using var content = body is null ? null : new StringContent(body, Encoding.UTF8, "application/json");
        using var response = await client.PostAsync($"/questions/{questionId}/flag", content, TestContext.Current.CancellationToken);
        return response.StatusCode;
    }

    private async Task<List<(Guid Attempt, Guid Question)>> OpenAsync(User user, Guid topicId, Guid blockId)
    {
        using var client = ClientFor(user);
        using var response = await client.PostAsJsonAsync("/quizzes", new { topicId, blockId, size = 3 }, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        return [.. body.GetProperty("questions").EnumerateArray().Select(entry => (entry.GetProperty("id").GetGuid(), entry.GetProperty("questionId").GetGuid()))];
    }

    private async Task<(Guid TopicId, Question Question)> AddTopicAsync(User user)
    {
        var topicId = Guid.NewGuid();
        await service.AddKnownTopicAsync(user.Id, topicId);
        return (topicId, await AddQuestionAsync(user, topicId));
    }

    private async Task<Question> AddQuestionAsync(User user, Guid topicId)
    {
        var question = Question.Create(
            Guid.NewGuid(), user.Id, topicId, Guid.NewGuid(), 0, Guid.NewGuid(), "Was ist 2 + 2?", ["3", "4"], 1, "Zwei und zwei ist vier.", 1,
            "simulated", "questions-1", Seed.Now);
        using var scope = service.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AssessmentDbContext>();
        db.Questions.Add(question);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        return question;
    }

    private Question Stored(Guid questionId) =>
        Query(db => db.Questions.IgnoreQueryFilters().AsNoTracking().Single(question => question.Id == questionId));

    private List<ItemFlagged> Sent(Guid questionId) =>
        Query(db => db.Set<OutboxMessage>().AsNoTracking().Where(message => message.Subject == Subject).Select(message => message.Payload).ToList())
            .Select(payload => JsonSerializer.Deserialize<ItemFlagged>(payload, JsonSerializerOptions.Web)!)
            .Where(flagged => flagged.ItemId == questionId)
            .ToList();

    private HttpClient ClientFor(User user)
    {
        var client = service.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", user.Token);
        return client;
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