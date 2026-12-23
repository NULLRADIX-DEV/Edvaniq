using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;

using Edvaniq.BuildingBlocks.Contracts;
using Edvaniq.BuildingBlocks.Messaging;
using Edvaniq.Services.Assessment.Domain;
using Edvaniq.Services.Assessment.Infrastructure;
using Edvaniq.Services.Knowledge.Contracts;
using Edvaniq.Testing;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Services.Assessment.IntegrationTests;

// #1225: the mistakes and refreshers of a review block, next to the block's normal quiz.
public sealed class ReviewQuizTests(ServiceFactory service) : IClassFixture<ServiceFactory>
{
    private const string Consumer = $"{InfrastructureExtensions.ServiceKey}-TopicsChangedHandler";

    private readonly string _alice = $"alice-{Guid.NewGuid():N}";

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task NamedQuestionsComeFirst_ThenAtMostTheCountOfEachTopic_NoneTwice()
    {
        var (first, firstQuestions) = await AddTopicAsync(questions: 5);
        var (second, secondQuestions) = await AddTopicAsync(questions: 2);
        Guid[] named = [firstQuestions[3], secondQuestions[0], firstQuestions[1]];

        var review = await ReviewAsync(Guid.NewGuid(), named.Append(named[0]), (first, 2), (second, 4));

        var ids = review.Questions.Select(question => question.QuestionId).ToList();
        Assert.Equal(named, ids.Take(3));
        Assert.Equal(ids.Count, ids.Distinct().Count());
        Assert.Equal(2, ids.Skip(3).Count(firstQuestions.Contains));
        Assert.Equal([secondQuestions[1]], ids.Skip(5));
        Assert.All(review.Questions, question =>
            Assert.Equal(firstQuestions.Contains(question.QuestionId) ? first : second, question.TopicId));
    }

    [Fact]
    public async Task SecondCall_GivesTheSameSet_WithTheAnswers()
    {
        var (topic, questions) = await AddTopicAsync(questions: 6);
        var block = Guid.NewGuid();
        var review = await ReviewAsync(block, [questions[0], questions[1]], (topic, 2));
        await AnswerAsync(review.Questions[0].Id, option: 1);
        await AnswerAsync(review.Questions[2].Id, option: 0);

        var again = await ReviewAsync(block, [questions[5]]);

        Assert.Equal(review.Id, again.Id);
        Assert.Equal(review.Questions.Select(question => question.Id), again.Questions.Select(question => question.Id));
        Assert.Equal([true, null, false, null], again.Questions.Select(question => question.Correct));
    }

    [Fact]
    public async Task FlaggedHiddenAndGoneQuestions_AreLeftOut_TheRestComes()
    {
        var (topic, questions) = await AddTopicAsync(questions: 3);
        var (hidden, hiddenQuestions) = await AddTopicAsync(questions: 2, hidden: true);
        await FlagAsync(questions[0]);

        var review = await ReviewAsync(Guid.NewGuid(), [questions[0], Guid.NewGuid(), hiddenQuestions[0], questions[1]], (topic, 5), (hidden, 2));

        Assert.Equal([questions[1], questions[2]], review.Questions.Select(question => question.QuestionId));
    }

    // Flagged or without a topic since the first call. The answered one stays.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task QuestionsLostAfterTheFirstCall_DropOut_WithoutAnError(bool topicDeleted)
    {
        var goal = Guid.NewGuid();
        var (kept, keptQuestions) = await AddTopicAsync(questions: 3);
        var (gone, goneQuestions) = await AddTopicAsync(questions: 1);
        await DeliverAsync(new TopicsChanged(_alice, goal, Seed.Now, [kept, gone], []));
        var block = Guid.NewGuid();
        var review = await ReviewAsync(block, [keptQuestions[0], goneQuestions[0], keptQuestions[1], keptQuestions[2]]);
        await AnswerAsync(review.Questions[0].Id, option: 1);
        await FlagAsync(keptQuestions[0]);
        await FlagAsync(keptQuestions[1]);

        await DeliverAsync(new TopicsChanged(
            _alice, goal, Seed.Now.AddSeconds(1), [kept], [], DeletedTopics: topicDeleted ? [new(gone, false)] : null));
        var again = await ReviewAsync(block, []);

        Assert.Equal(review.Id, again.Id);
        Assert.Equal([review.Questions[0].Id, review.Questions[3].Id], again.Questions.Select(question => question.Id));
    }

    [Fact]
    public async Task NothingLeftToAsk_IsAConflict_AndStoresNothing()
    {
        var (topic, _) = await AddTopicAsync(questions: 0);
        var block = Guid.NewGuid();

        using var response = await PostReviewAsync(_alice, block, [Guid.NewGuid()], (topic, 3));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("Zu diesem Block gibt es gerade keine Fragen.", (await BodyAsync(response)).GetProperty("title").GetString());
        Assert.Empty(QuizzesOf(block));
    }

    // Both on one block, whichever is opened first.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReviewAndQuiz_ShareABlock_AndNeverGiveEachOthersQuestions(bool reviewFirst)
    {
        var (topic, questions) = await AddTopicAsync(questions: 6);
        var block = Guid.NewGuid();
        QuizDto review, quiz;
        if (reviewFirst)
        {
            review = await ReviewAsync(block, [questions[0], questions[1]]);
            quiz = await QuizAsync(topic, block, size: 4);
            Assert.Equal(questions.Skip(2).Order(), quiz.Questions.Select(question => question.QuestionId).Order());
        }
        else
        {
            quiz = await QuizAsync(topic, block, size: 4);
            review = await ReviewAsync(block, [questions[0], questions[1]]);
        }

        var (reviewAgain, quizAgain) = (await ReviewAsync(block, [questions[5]]), await QuizAsync(topic, block, size: 4));

        Assert.NotEqual(review.Id, quiz.Id);
        Assert.Equal([questions[0], questions[1]], review.Questions.Select(question => question.QuestionId));
        Assert.Equal((review.Id, quiz.Id), (reviewAgain.Id, quizAgain.Id));
        Assert.Equal(review.Questions.Select(question => question.Id), reviewAgain.Questions.Select(question => question.Id));
        Assert.Equal(quiz.Questions.Select(question => question.Id), quizAgain.Questions.Select(question => question.Id));
        Assert.Equal([BlockQuizKind.Review, BlockQuizKind.Topic], QuizzesOf(block).OrderBy(kind => $"{kind}"));
    }

    [Fact]
    public async Task Quiz_RepeatsReviewedQuestions_WhenNothingElseIsLeft()
    {
        var (topic, questions) = await AddTopicAsync(questions: 3);
        var (some, all) = (Guid.NewGuid(), Guid.NewGuid());
        await ReviewAsync(some, questions.Take(2));
        await ReviewAsync(all, questions);

        var filled = await QuizAsync(topic, some, size: 2);
        var repeated = await QuizAsync(topic, all, size: 3);

        Assert.Contains(questions[2], filled.Questions.Select(question => question.QuestionId));
        Assert.Equal(2, filled.Questions.Count);
        Assert.Equal(questions.Order(), repeated.Questions.Select(question => question.QuestionId).Order());
    }

    [Fact]
    public async Task CallsAtTheSameTime_LeaveOneOfEachKind()
    {
        var (topic, questions) = await AddTopicAsync(questions: 8);
        var block = Guid.NewGuid();

        var opened = await Task.WhenAll(Enumerable.Range(0, 8).Select(i =>
            i % 2 == 0 ? ReviewAsync(block, [questions[0]], (topic, 3)) : QuizAsync(topic, block, size: 3)));

        Assert.Single(opened.Where((_, i) => i % 2 == 0).Select(quiz => quiz.Id).Distinct());
        Assert.Single(opened.Where((_, i) => i % 2 == 1).Select(quiz => quiz.Id).Distinct());
        Assert.Equal([BlockQuizKind.Review, BlockQuizKind.Topic], QuizzesOf(block).OrderBy(kind => $"{kind}"));
    }

    // Asked the way Planning asks for the session result, with block and session.
    [Fact]
    public async Task Answers_OfReviewQuizAndSession_ComeTogether_WithTheirKind()
    {
        var (topic, questions) = await AddTopicAsync(questions: 8);
        var (block, session) = (Guid.NewGuid(), Guid.NewGuid());
        using var client = ClientFor(_alice);
        using var checks = await client.PostAsJsonAsync("/check-questions", new { topicId = topic, sessionId = session }, Cancel);
        var check = (await BodyAsync(checks)).GetProperty("questions")[0].GetProperty("id").GetGuid();
        var review = await ReviewAsync(block, [questions[0], questions[1]]);
        var quiz = await QuizAsync(topic, block, size: 2);
        await AnswerAsync(check, option: 1);
        await AnswerAsync(review.Questions[0].Id, option: 0);
        await AnswerAsync(quiz.Questions[0].Id, option: 1);

        var answers = (await client.GetFromJsonAsync<JsonElement>($"/answers?blockId={block}&sessionId={session}", Cancel))
            .GetProperty("answers").EnumerateArray()
            .ToDictionary(answer => answer.GetProperty("answerId").GetGuid(), answer => (
                answer.GetProperty("kind").GetString(), answer.GetProperty("topicId").GetGuid(), answer.GetProperty("correct").GetBoolean()));

        Assert.Equal(
            new()
            {
                [check] = ("check", topic, true),
                [review.Questions[0].Id] = ("review", topic, false),
                [quiz.Questions[0].Id] = ("quiz", topic, true),
            },
            answers);
    }

    [Fact]
    public async Task ForeignQuestionsTopicsAndBlocks_LookLikeUnknownOnes()
    {
        var (topic, questions) = await AddTopicAsync(questions: 3);
        var block = Guid.NewGuid();
        var review = await ReviewAsync(block, questions);
        var bob = $"bob-{Guid.NewGuid():N}";

        using var foreign = await PostReviewAsync(bob, block, questions, (topic, 3));
        using var unknown = await PostReviewAsync(bob, Guid.NewGuid(), [Guid.NewGuid()], (Guid.NewGuid(), 3));

        Assert.Equal(HttpStatusCode.Conflict, foreign.StatusCode);
        Assert.Equal(await WithoutTraceAsync(unknown), await WithoutTraceAsync(foreign));
        Assert.Equal(review.Questions.Select(question => question.Id), (await ReviewAsync(block, [])).Questions.Select(question => question.Id));
    }

    // A review names no topic, a deleted one must not take it along.
    [Fact]
    public async Task ReviewOfSeveralTopics_OutlivesOneOfThem()
    {
        var goal = Guid.NewGuid();
        var (kept, keptQuestions) = await AddTopicAsync(questions: 1);
        var (gone, goneQuestions) = await AddTopicAsync(questions: 1);
        await DeliverAsync(new TopicsChanged(_alice, goal, Seed.Now, [kept, gone], []));
        var block = Guid.NewGuid();
        await ReviewAsync(block, [keptQuestions[0], goneQuestions[0]]);
        await QuizAsync(gone, block, size: 1);

        await DeliverAsync(new TopicsChanged(_alice, goal, Seed.Now.AddSeconds(1), [kept], [], DeletedTopics: [new(gone, false)]));

        Assert.Equal([BlockQuizKind.Review], QuizzesOf(block));
    }

    [Theory]
    [InlineData("""{ "questionIds": ["6f0c1d0e-6f43-4d0a-9d0f-0a4f6f1c2b3a"] }""", "BlockId", "Es fehlt der Block.")]
    [InlineData("""{ "blockId": "6f0c1d0e-6f43-4d0a-9d0f-0a4f6f1c2b3a", "refresh": [{ "topicId": "6f0c1d0e-6f43-4d0a-9d0f-0a4f6f1c2b3a", "count": 0 }] }""", "Refresh", "Jedes Thema braucht eine Zahl zwischen 1 und 20.")]
    [InlineData("""{ "blockId": "6f0c1d0e-6f43-4d0a-9d0f-0a4f6f1c2b3a", "refresh": [null] }""", "Refresh", "Jedes Thema braucht eine Zahl zwischen 1 und 20.")]
    [InlineData("""{ "blockId": "6f0c1d0e-6f43-4d0a-9d0f-0a4f6f1c2b3a", "questionIds": ["6f0c1d0e-6f43-4d0a-9d0f-0a4f6f1c2b3a"], "refresh": [{ "topicId": "6f0c1d0e-6f43-4d0a-9d0f-0a4f6f1c2b3a", "count": 20 }] }""", "QuestionIds", "Höchstens 20 Fragen in einem Block.")]
    public async Task BrokenRequest_IsTurnedAway(string body, string field, string message)
    {
        using var client = ClientFor(_alice);
        using var content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");

        using var response = await client.PostAsync("/quizzes/review", content, Cancel);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var errors = (await BodyAsync(response)).GetProperty("errors").EnumerateObject().ToList();
        Assert.Equal(field, Assert.Single(errors).Name, ignoreCase: true);
        Assert.Equal(message, errors[0].Value[0].GetString());
    }

    private sealed record QuizDto(Guid Id, Guid BlockId, List<QuestionDto> Questions);

    private sealed record QuestionDto(Guid Id, Guid QuestionId, Guid TopicId, bool Answered, bool? Correct);

    // Single choice, the right option is 1.
    private async Task<(Guid Topic, List<Guid> Questions)> AddTopicAsync(int questions, bool hidden = false)
    {
        var topic = Guid.NewGuid();
        var ids = Enumerable.Range(0, questions).Select(_ => Guid.NewGuid()).ToList();
        using var scope = service.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AssessmentDbContext>();
        db.KnownTopics.Add(KnownTopic.Create(_alice, topic, Guid.Empty, hidden));
        db.Questions.AddRange(ids.Select((id, i) => Question.Create(
            id, _alice, topic, Guid.NewGuid(), 0, Guid.NewGuid(), $"Frage {i}", ["3", "4"], 1, "Zwei und zwei ist vier.", 1,
            "simulated", "questions-1", Seed.Now)));
        await db.SaveChangesAsync(Cancel);
        return (topic, ids);
    }

    private HttpClient ClientFor(string user)
    {
        var client = service.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Create(user));
        return client;
    }

    // An empty request is refused, a later call names some unknown question.
    private async Task<QuizDto> ReviewAsync(Guid block, IEnumerable<Guid> questionIds, params (Guid Topic, int Count)[] refresh)
    {
        var ids = questionIds.DefaultIfEmpty(Guid.NewGuid());
        using var response = await PostReviewAsync(_alice, block, ids, refresh);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<QuizDto>(Cancel))!;
    }

    private async Task<HttpResponseMessage> PostReviewAsync(
        string user, Guid block, IEnumerable<Guid> questionIds, params (Guid Topic, int Count)[] refresh)
    {
        using var client = ClientFor(user);
        return await client.PostAsJsonAsync(
            "/quizzes/review",
            new { blockId = block, questionIds, refresh = refresh.Select(topic => new { topicId = topic.Topic, count = topic.Count }) },
            Cancel);
    }

    private async Task<QuizDto> QuizAsync(Guid topic, Guid block, int size)
    {
        using var client = ClientFor(_alice);
        using var response = await client.PostAsJsonAsync("/quizzes", new { topicId = topic, blockId = block, size }, Cancel);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<QuizDto>(Cancel))!;
    }

    private async Task AnswerAsync(Guid attempt, int option)
    {
        using var client = ClientFor(_alice);
        using var response = await client.PostAsJsonAsync($"/attempts/{attempt}/answer", new { option, responseTimeMs = 0 }, Cancel);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private async Task FlagAsync(Guid question)
    {
        using var client = ClientFor(_alice);
        using var response = await client.PostAsync($"/questions/{question}/flag", null, Cancel);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    private static Task<JsonElement> BodyAsync(HttpResponseMessage response) => response.Content.ReadFromJsonAsync<JsonElement>(Cancel);

    private static async Task<string> WithoutTraceAsync(HttpResponseMessage response)
    {
        var problem = JsonNode.Parse(await response.Content.ReadAsStringAsync(Cancel))!.AsObject();
        problem.Remove("traceId");
        return $"{(int)response.StatusCode} {problem.ToJsonString()}";
    }

    private List<BlockQuizKind> QuizzesOf(Guid block) =>
        Query(db => db.BlockQuizzes.IgnoreQueryFilters().Where(quiz => quiz.BlockId == block).Select(quiz => quiz.Kind).ToList());

    private async Task DeliverAsync(TopicsChanged changed)
    {
        var id = Guid.NewGuid();
        await service.Services.GetRequiredService<InMemoryTransport>().PublishAsync(
            new OutgoingMessage(EventRoute.For(typeof(TopicsChanged)).Subject, id, JsonSerializer.Serialize(changed, JsonSerializerOptions.Web), null), Cancel);
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (Query(db => db.Set<InboxMessage>().Count(entry => entry.MessageId == id && entry.Consumer == Consumer)) == 0)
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
}