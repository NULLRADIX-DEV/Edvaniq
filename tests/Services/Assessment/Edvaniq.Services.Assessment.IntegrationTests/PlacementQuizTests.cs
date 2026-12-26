using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

using Edvaniq.Services.Assessment.Application;
using Edvaniq.Services.Assessment.Domain;
using Edvaniq.Services.Assessment.Infrastructure;
using Edvaniq.Testing;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Services.Assessment.IntegrationTests;

// #549: the fixed questions of a goal's short test and when there is one
public sealed class PlacementQuizTests(ServiceFactory service) : IClassFixture<ServiceFactory>
{
    private readonly string _alice = $"alice-{Guid.NewGuid():N}";
    private readonly Guid _goal = Guid.NewGuid();

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task EveryShownTopTopic_GetsTwoQuestions_OthersGetNone()
    {
        var (first, second) = (await AddTopicAsync(questions: 5), await AddTopicAsync(questions: 2));
        await AddTopicAsync(questions: 5, topLevel: false);
        await AddTopicAsync(questions: 0, topLevel: false);
        await AddTopicAsync(questions: 0, hidden: true);
        await AddTopicAsync(questions: 0, goal: Guid.NewGuid());

        var before = await LookAsync();
        var quiz = await OpenAsync();

        Assert.Equal(("available", 0), (before.Status, before.Questions.Count));
        Assert.Equal((_goal, "started"), (quiz.LearningGoalId, quiz.Status));
        Assert.Equal(
            new Dictionary<Guid, int> { [first] = 2, [second] = 2 },
            quiz.Questions.GroupBy(question => question.TopicId).ToDictionary(group => group.Key, group => group.Count()));
        Assert.Equal(4, quiz.Questions.Select(question => question.QuestionId).Distinct().Count());
        Assert.All(quiz.Questions, question => Assert.False(question.Answered));
    }

    [Fact]
    public async Task ManyTopTopics_GetOneQuestionEach()
    {
        var topics = new List<Guid>();
        for (var i = 0; i <= PlacementQuizOpener.MaxTopicsWithTwo; i++)
        {
            topics.Add(await AddTopicAsync(questions: 2));
        }

        Assert.Equal(topics.Order(), (await OpenAsync()).Questions.Select(question => question.TopicId).Order());
    }

    [Fact]
    public async Task ResumedTest_KeepsItsQuestions_WhenThePoolGrowsOrANewTopicIsNotReady()
    {
        var topic = await AddTopicAsync(questions: 2);
        var quiz = await OpenAsync();
        await AddQuestionsAsync(topic, 20);
        await AddTopicAsync(questions: 0);

        var (looked, opened) = (await LookAsync(), await OpenAsync());

        Assert.Equal(("started", "started"), (looked.Status, opened.Status));
        Assert.Equal(Ids(quiz), Ids(looked));
        Assert.Equal(Ids(quiz), Ids(opened));
    }

    // Without questions like a topic the user added, it never gets any.
    [Theory]
    [InlineData(1)]
    [InlineData(0)]
    public async Task OneTopTopicNotReady_MeansNoTest(int questions)
    {
        await AddTopicAsync(questions: 5);
        await AddTopicAsync(questions);

        await AssertUnavailableAsync();
    }

    [Fact]
    public async Task TopicFromBeforeTheLevelsCame_MeansNoTest()
    {
        await AddTopicAsync(questions: 5);
        await AddTopicAsync(questions: 5, topLevel: null);

        await AssertUnavailableAsync();
    }

    [Fact]
    public async Task FlaggedQuestions_CountForNoPool_AndAreNeverPicked()
    {
        var topic = await AddTopicAsync(questions: 3);
        var flagged = QuestionsOf(topic)[0];
        await FlagAsync(flagged);

        Assert.DoesNotContain(flagged, (await OpenAsync()).Questions.Select(question => question.QuestionId));

        var other = await AddTopicAsync(questions: 2, goal: Guid.NewGuid());
        await FlagAsync(QuestionsOf(other)[0]);
        Assert.Equal("unavailable", (await LookAsync(GoalOf(other))).Status);
    }

    [Fact]
    public async Task QuestionFlaggedLater_DropsOut_AndIsNotReplaced()
    {
        await AddTopicAsync(questions: 5);
        var quiz = await OpenAsync();
        await FlagAsync(quiz.Questions[0].QuestionId);

        Assert.Equal([quiz.Questions[1].Id], Ids(await OpenAsync()));
    }

    // Every question flagged: no test instead of an empty one, and no new one either.
    [Fact]
    public async Task AllQuestionsFlaggedLater_MeansNoTest()
    {
        await AddTopicAsync(questions: 5);
        foreach (var question in (await OpenAsync()).Questions)
        {
            await FlagAsync(question.QuestionId);
        }

        await AssertUnavailableAsync(stored: 1);
    }

    [Fact]
    public async Task TopicHiddenLater_PausesItsQuestions_ShownAgainTheyAreBack()
    {
        var (kept, hidden) = (await AddTopicAsync(questions: 2), await AddTopicAsync(questions: 2));
        var quiz = await OpenAsync();

        await HideAsync(hidden, true);
        var without = await OpenAsync();
        await HideAsync(hidden, false);

        Assert.Equal([kept, kept], without.Questions.Select(question => question.TopicId));
        Assert.Equal(Ids(quiz), Ids(await OpenAsync()));
    }

    [Fact]
    public async Task CallsAtTheSameTime_LeaveOneTest()
    {
        await AddTopicAsync(questions: 20);

        var opened = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => OpenAsync()));

        Assert.All(opened, quiz => Assert.Equal(Ids(opened[0]), Ids(quiz)));
        Assert.Equal(1, Tests());
    }

    [Fact]
    public async Task ForeignGoal_LooksLikeAnUnknownOne()
    {
        await AddTopicAsync(questions: 5);
        await OpenAsync();
        var bob = $"bob-{Guid.NewGuid():N}";

        var (foreign, unknown) = (await LookAsync(_goal, bob), await LookAsync(Guid.NewGuid(), bob));
        using var foreignOpened = await PostAsync(_goal, bob);
        using var unknownOpened = await PostAsync(Guid.NewGuid(), bob);

        Assert.Equal(("unavailable", 0), (foreign.Status, foreign.Questions.Count));
        Assert.Equal((foreign.Status, foreign.Questions.Count), (unknown.Status, unknown.Questions.Count));
        Assert.Equal(await WithoutTraceAsync(unknownOpened), await WithoutTraceAsync(foreignOpened));
    }

    // Neither a solution nor a hint, not on the normal routes either.
    [Fact]
    public async Task Question_ShowsNoSolution_AndTheNormalRoutesDontFindIt()
    {
        await AddTopicAsync(questions: 2);
        using var response = await PostAsync(_goal, _alice);
        var question = (await response.Content.ReadFromJsonAsync<JsonElement>(Cancel)).GetProperty("questions")[0];
        var id = question.GetProperty("id").GetGuid();

        Assert.Equal(
            ["aiGenerated", "answered", "documentId", "id", "options", "questionId", "result", "text", "topicId", "type"],
            question.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
        Assert.Equal(JsonValueKind.Null, question.GetProperty("result").ValueKind);
        Assert.True(question.GetProperty("aiGenerated").GetBoolean());
        var asked = question.GetProperty("questionId").GetGuid();
        Assert.Equal(
            Query(db => db.Questions.IgnoreQueryFilters().Single(entry => entry.Id == asked).DocumentId),
            question.GetProperty("documentId").GetGuid());
        using var client = ClientFor(_alice);
        using var answer = await client.PostAsJsonAsync($"/attempts/{id}/answer", new { option = 1, responseTimeMs = 0 }, Cancel);
        using var solution = await client.PostAsJsonAsync($"/attempts/{id}/answer", new { showSolution = true, responseTimeMs = 0 }, Cancel);
        using var card = await client.PostAsync($"/attempts/{id}/card", null, Cancel);
        Assert.All([answer, solution, card], refused => Assert.Equal(HttpStatusCode.NotFound, refused.StatusCode));
        Assert.All((await LookAsync()).Questions, entry => Assert.False(entry.Answered));
    }

    [Theory]
    [InlineData("", "Es fehlt das Lernziel.")]
    [InlineData("?learningGoalId=abc", "Das Lernziel ist keine GUID.")]
    public async Task LookupWithoutAGoal_IsTurnedAway(string query, string message)
    {
        using var client = ClientFor(_alice);
        using var response = await client.GetAsync($"/quizzes/placement{query}", Cancel);

        await AssertInvalidAsync(response, message);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{ "learningGoalId": "00000000-0000-0000-0000-000000000000" }""")]
    public async Task StartWithoutAGoal_IsTurnedAway(string body)
    {
        using var client = ClientFor(_alice);
        using var content = new StringContent(body, Encoding.UTF8, "application/json");
        using var response = await client.PostAsync("/quizzes/placement", content, Cancel);

        await AssertInvalidAsync(response, "Es fehlt das Lernziel.");
    }

    private sealed record QuizDto(Guid LearningGoalId, string Status, List<QuestionDto> Questions);

    private sealed record QuestionDto(Guid Id, Guid QuestionId, Guid TopicId, bool Answered);

    private static IEnumerable<Guid> Ids(QuizDto quiz) => quiz.Questions.Select(question => question.Id);

    private static async Task AssertInvalidAsync(HttpResponseMessage response, string message)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var errors = (await response.Content.ReadFromJsonAsync<JsonElement>(Cancel)).GetProperty("errors");
        Assert.Equal(message, errors.GetProperty("learningGoalId")[0].GetString());
    }

    private async Task AssertUnavailableAsync(int stored = 0)
    {
        var looked = await LookAsync();
        using var response = await PostAsync(_goal, _alice);

        Assert.Equal(("unavailable", 0), (looked.Status, looked.Questions.Count));
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(Cancel);
        Assert.Equal("notReady", problem.GetProperty("code").GetString());
        Assert.Equal("Der Kurztest ist gerade nicht verfügbar.", problem.GetProperty("title").GetString());
        Assert.Equal(stored, Tests());
    }

    private async Task<Guid> AddTopicAsync(int questions, bool? topLevel = true, bool hidden = false, Guid? goal = null)
    {
        var topic = Guid.NewGuid();
        using (var scope = service.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AssessmentDbContext>();
            db.KnownTopics.Add(KnownTopic.Create(_alice, topic, goal ?? _goal, hidden, topLevel));
            await db.SaveChangesAsync(Cancel);
        }

        await AddQuestionsAsync(topic, questions);
        return topic;
    }

    private async Task AddQuestionsAsync(Guid topic, int count)
    {
        using var scope = service.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AssessmentDbContext>();
        db.Questions.AddRange(Enumerable.Range(0, count).Select(i => Question.Create(
            Guid.NewGuid(), _alice, topic, Guid.NewGuid(), 0, Guid.NewGuid(), $"Frage {i}", ["3", "4"], 1, "Zwei und zwei ist vier.", 1,
            "simulated", "questions-1", Seed.Now)));
        await db.SaveChangesAsync(Cancel);
    }

    private async Task HideAsync(Guid topic, bool hidden)
    {
        using var scope = service.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AssessmentDbContext>();
        await db.KnownTopics.IgnoreQueryFilters().Where(entry => entry.TopicId == topic)
            .ExecuteUpdateAsync(update => update.SetProperty(entry => entry.Hidden, hidden), Cancel);
    }

    private HttpClient ClientFor(string user)
    {
        var client = service.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Create(user));
        return client;
    }

    private async Task<QuizDto> LookAsync(Guid? goal = null, string? user = null)
    {
        using var client = ClientFor(user ?? _alice);
        return (await client.GetFromJsonAsync<QuizDto>($"/quizzes/placement?learningGoalId={goal ?? _goal}", Cancel))!;
    }

    private async Task<QuizDto> OpenAsync()
    {
        using var response = await PostAsync(_goal, _alice);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<QuizDto>(Cancel))!;
    }

    private async Task<HttpResponseMessage> PostAsync(Guid goal, string user)
    {
        using var client = ClientFor(user);
        return await client.PostAsJsonAsync("/quizzes/placement", new { learningGoalId = goal }, Cancel);
    }

    private async Task FlagAsync(Guid question)
    {
        using var client = ClientFor(_alice);
        using var response = await client.PostAsync($"/questions/{question}/flag", null, Cancel);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    private static async Task<string> WithoutTraceAsync(HttpResponseMessage response)
    {
        var problem = JsonNode.Parse(await response.Content.ReadAsStringAsync(Cancel))!.AsObject();
        problem.Remove("traceId");
        return $"{(int)response.StatusCode} {problem.ToJsonString()}";
    }

    private int Tests() => Query(db => db.BlockQuizzes.IgnoreQueryFilters().Count(quiz => quiz.OwnerId == _alice));

    private List<Guid> QuestionsOf(Guid topic) =>
        Query(db => db.Questions.IgnoreQueryFilters().Where(question => question.TopicId == topic).Select(question => question.Id).ToList());

    private Guid GoalOf(Guid topic) =>
        Query(db => db.KnownTopics.IgnoreQueryFilters().Single(entry => entry.TopicId == topic).LearningGoalId);

    private T Query<T>(Func<AssessmentDbContext, T> query)
    {
        using var scope = service.Services.CreateScope();
        return query(scope.ServiceProvider.GetRequiredService<AssessmentDbContext>());
    }
}