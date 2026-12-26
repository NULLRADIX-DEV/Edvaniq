using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;

using Edvaniq.BuildingBlocks.Contracts;
using Edvaniq.BuildingBlocks.Messaging;
using Edvaniq.Services.Assessment.Application;
using Edvaniq.Services.Assessment.Contracts;
using Edvaniq.Services.Assessment.Domain;
using Edvaniq.Services.Assessment.Infrastructure;
using Edvaniq.Services.Knowledge.Contracts;
using Edvaniq.Testing;

using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Services.Assessment.IntegrationTests;

// #550: a short test shows and reports nothing before its end, and there is one per goal
public sealed class PlacementAnswerTests(RetentionFactory service) : IClassFixture<RetentionFactory>
{
    private const string Consumer = $"{InfrastructureExtensions.ServiceKey}-TopicsChangedHandler";

    private readonly string _alice = $"alice-{Guid.NewGuid():N}";
    private readonly Guid _goal = Guid.NewGuid();

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Answer_SaysNothing_AndTheFirstOneCounts()
    {
        await AddTopicAsync();
        var quiz = await OpenAsync();
        var id = quiz.Questions[0].Id;
        service.Time.Advance(TimeSpan.FromSeconds(10));

        using var first = await AnswerAsync(id, option: 1, responseTimeMs: 1200);
        using var second = await AnswerAsync(id, option: 0, responseTimeMs: 9000);

        Assert.Equal((HttpStatusCode.NoContent, HttpStatusCode.NoContent), (first.StatusCode, second.StatusCode));
        Assert.Empty(await first.Content.ReadAsStringAsync(Cancel));
        var stored = Query(db => db.Attempts.IgnoreQueryFilters().Single(attempt => attempt.Id == id));
        Assert.Equal((1, 1200, true), (stored.Option, stored.ResponseTimeMs, stored.Placement));
        var resumed = await OpenAsync();
        Assert.Equal("started", resumed.Status);
        Assert.Equal([true, false], resumed.Questions.Select(question => question.Answered));
        Assert.All(resumed.Questions, question => Assert.Null(question.Result));
        Assert.Empty(Records());
    }

    [Fact]
    public async Task Finish_ShowsTheResult_AndReportsOnlyTheAnswers_Once()
    {
        var topic = await AddTopicAsync();
        var quiz = await OpenAsync();
        (await AnswerAsync(quiz.Questions[1].Id, option: 0)).Dispose();

        var finished = await FinishAsync();
        var again = await FinishAsync();
        var opened = await OpenAsync();

        Assert.All([finished, again, opened, await LookAsync()], look =>
        {
            Assert.Equal("finished", look.Status);
            Assert.Equal(quiz.Questions.Select(question => question.Id), look.Questions.Select(question => question.Id));
        });
        Assert.Equal((null, 0), (finished.Questions[0].Result!.Correct, finished.Questions[0].Result!.Chosen.Count));
        var result = finished.Questions[1].Result!;
        Assert.Equal((false, 0, 1), (result.Correct, Assert.Single(result.Chosen), Assert.Single(result.Answers)));
        Assert.Equal("Zwei und zwei ist vier.", result.Explanation);
        var record = Assert.Single(Records());
        Assert.Equal((quiz.Questions[1].Id, topic, false), (record.AnswerId, record.TopicId, record.Correct));
        Assert.Equal((Contracts.Mode.Placement, null), (record.Source, record.SessionId));
    }

    [Fact]
    public async Task FinishedTest_TakesNoOpenQuestion_ButAnAnswerSentAgain()
    {
        await AddTopicAsync();
        var quiz = await OpenAsync();
        (await AnswerAsync(quiz.Questions[0].Id, option: 1)).Dispose();
        await FinishAsync();

        using var again = await AnswerAsync(quiz.Questions[0].Id, option: 1);
        using var late = await AnswerAsync(quiz.Questions[1].Id, option: 1);

        Assert.Equal(HttpStatusCode.NoContent, again.StatusCode);
        await AssertConflictAsync(late, "finished", "Der Kurztest ist schon abgeschlossen.");
        Assert.Single(Records());
    }

    // Skipping needs no call, and an end without any answer would waste the only try.
    [Fact]
    public async Task FinishWithoutAnAnswer_IsRefused_AndTheTestGoesOn()
    {
        await AddTopicAsync();
        await OpenAsync();

        using var response = await PostAsync("finish", new { learningGoalId = _goal });

        await AssertConflictAsync(response, "nothingAnswered", "Du hast noch keine Frage beantwortet.");
        Assert.Equal("started", (await LookAsync()).Status);
    }

    [Fact]
    public async Task WhatIsNotTheUsers_IsNotFound()
    {
        await AddTopicAsync();
        var quiz = await OpenAsync();
        using var bob = ClientFor($"bob-{Guid.NewGuid():N}");

        await IsolationCheck.LooksUnknownAsync(
            bob, "POST", id => $"/quizzes/placement/questions/{id}/answer", quiz.Questions[0].Id, _ => new { option = 1, responseTimeMs = 0 });
        await IsolationCheck.LooksUnknownAsync(bob, "POST", _ => "/quizzes/placement/finish", _goal, id => new { learningGoalId = id });

        var after = await LookAsync();
        Assert.Equal("started", after.Status);
        Assert.All(after.Questions, question => Assert.False(question.Answered));
        Assert.Empty(Records());
    }

    [Theory]
    [InlineData("""{ "responseTimeMs": 0 }""", "option", "Gib genau eins an: eine Antwort oder mehrere Antworten.")]
    [InlineData("""{ "option": 1, "options": [1], "responseTimeMs": 0 }""", "option", "Gib genau eins an: eine Antwort oder mehrere Antworten.")]
    [InlineData("""{ "option": 1 }""", "responseTimeMs", "Die Antwortzeit fehlt oder ist negativ.")]
    [InlineData("""{ "option": 7, "responseTimeMs": 0 }""", "option", "Diese Antwort gibt es bei der Frage nicht.")]
    public async Task BrokenAnswer_IsTurnedAway(string body, string field, string message)
    {
        await AddTopicAsync();
        var quiz = await OpenAsync();

        using var response = await PostAsync($"questions/{quiz.Questions[0].Id}/answer", JsonSerializer.Deserialize<JsonElement>(body));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var errors = (await response.Content.ReadFromJsonAsync<JsonElement>(Cancel)).GetProperty("errors");
        Assert.Equal(message, errors.GetProperty(field)[0].GetString());
    }

    // Wrong answers of the test are no mistakes and belong to no block.
    [Fact]
    public async Task Answers_StayOutOfMistakesAndBlockAnswers()
    {
        await AddTopicAsync();
        var quiz = await OpenAsync();
        (await AnswerAsync(quiz.Questions[0].Id, option: 0)).Dispose();
        await FinishAsync();
        using var client = ClientFor(_alice);

        var mistakes = await client.GetStringAsync($"/answers/mistakes?learningGoalId={_goal}", Cancel);
        var answers = await client.GetStringAsync($"/answers?blockId={_goal}", Cancel);

        Assert.DoesNotContain(quiz.Questions[0].QuestionId.ToString(), mistakes, StringComparison.Ordinal);
        Assert.DoesNotContain(quiz.Questions[0].Id.ToString(), answers, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Retention_TakesTheAnswers_ButTheTestStaysDone()
    {
        await AddTopicAsync();
        (await AnswerAsync((await OpenAsync()).Questions[0].Id, option: 1)).Dispose();
        await FinishAsync();
        var openGoal = Guid.NewGuid();
        await AddTopicAsync(openGoal);
        await OpenAsync(openGoal);

        service.Time.Advance(TimeSpan.FromDays(Attempt.RetentionDays) + TimeSpan.FromHours(1));
        service.Services.GetRequiredService<AttemptRetention>().RunOnce(Cancel);

        var done = await OpenAsync();
        Assert.Equal(("finished", 0), (done.Status, done.Questions.Count));
        Assert.False(Query(db => db.Attempts.IgnoreQueryFilters().Any(attempt => attempt.OwnerId == _alice)));
        Assert.Equal("available", (await LookAsync(openGoal)).Status);
    }

    [Fact]
    public async Task HidingEveryTopic_KeepsTheTestDone_LosingThemAllStartsOver()
    {
        var topic = await AddTopicAsync();
        await DeliverAsync(new TopicsChanged(_alice, _goal, Seed.Now, [topic], [], []));
        (await AnswerAsync((await OpenAsync()).Questions[0].Id, option: 1)).Dispose();
        await FinishAsync();

        await DeliverAsync(new TopicsChanged(_alice, _goal, Seed.Now.AddSeconds(-1), [], [], []));
        await DeliverAsync(new TopicsChanged(_alice, _goal, Seed.Now.AddSeconds(1), [], [topic], []));
        Assert.Equal("finished", (await LookAsync()).Status);

        var gone = new TopicsChanged(_alice, _goal, Seed.Now.AddSeconds(2), [], [], [], DeletedTopics: [new(topic, false)]);
        await DeliverAsync(gone);
        Assert.Equal("unavailable", (await LookAsync()).Status);
        Assert.Equal(0, Tests());

        await AddTopicAsync();
        await OpenAsync();
        await DeliverAsync(gone);
        Assert.Equal("started", (await LookAsync()).Status);
    }

    [Fact]
    public async Task AnswerDuringTheEnd_IsReportedToo()
    {
        await AddTopicAsync();
        var quiz = await OpenAsync();
        (await AnswerAsync(quiz.Questions[0].Id, option: 1)).Dispose();

        var outcome = await RaceAsync(
            answers => answers.FinishAsync(_goal, Cancel),
            async () => (await AnswerAsync(quiz.Questions[1].Id, option: 0)).Dispose());

        Assert.Equal(PlacementFinishOutcome.Finished, outcome);
        Assert.Equal(quiz.Questions.Select(question => question.Id).Order(), Records().Select(record => record.AnswerId).Order());
    }

    [Fact]
    public async Task EndDuringAnAnswer_LeavesTheQuestionOpen()
    {
        await AddTopicAsync();
        var quiz = await OpenAsync();
        (await AnswerAsync(quiz.Questions[0].Id, option: 1)).Dispose();

        var outcome = await RaceAsync(
            answers => answers.AnswerAsync(quiz.Questions[1].Id, [1], 0, Cancel),
            async () => await FinishAsync());

        Assert.Equal(PlacementAnswerOutcome.Finished, outcome);
        Assert.Equal([true, false], (await LookAsync()).Questions.Select(question => question.Answered));
        Assert.Equal(quiz.Questions[0].Id, Assert.Single(Records()).AnswerId);
    }

    [Fact]
    public async Task GoalDeletedDuringTheEnd_ReportsNothing_AndLeavesNothing()
    {
        var topic = await AddTopicAsync();
        (await AnswerAsync((await OpenAsync()).Questions[0].Id, option: 1)).Dispose();

        var outcome = await RaceAsync(
            answers => answers.FinishAsync(_goal, Cancel),
            () => DeliverAsync(new TopicsChanged(_alice, _goal, Seed.Now, [], [], [], DeletedTopics: [new(topic, false)])));

        Assert.Equal(PlacementFinishOutcome.NotFound, outcome);
        Assert.Empty(Records());
        Assert.Equal(0, Tests());
    }

    [Fact]
    public async Task TopicDeletedDuringTheEnd_IsNotReported()
    {
        var (kept, gone) = (await AddTopicAsync(), await AddTopicAsync());
        foreach (var question in (await OpenAsync()).Questions)
        {
            (await AnswerAsync(question.Id, option: 1)).Dispose();
        }

        var outcome = await RaceAsync(
            answers => answers.FinishAsync(_goal, Cancel),
            () => DeliverAsync(new TopicsChanged(_alice, _goal, Seed.Now, [kept], [], [], DeletedTopics: [new(gone, false)])));

        Assert.Equal(PlacementFinishOutcome.Finished, outcome);
        Assert.Equal([kept, kept], Records().Select(record => record.TopicId));
    }

    private sealed record QuizDto(string Status, List<QuestionDto> Questions);

    private sealed record QuestionDto(Guid Id, Guid QuestionId, bool Answered, ResultDto? Result);

    private sealed record ResultDto(bool? Correct, List<int> Chosen, List<int> Answers, string Explanation);

    // Runs the call as Alice, with something else happening right before its first save.
    private async Task<T> RaceAsync<T>(Func<PlacementQuizAnswers, Task<T>> call, Func<Task> meanwhile)
    {
        using var scope = service.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<IHttpContextAccessor>().HttpContext =
            new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", _alice)], "test")) };
        var quizzes = new RacingQuizzes(scope.ServiceProvider.GetRequiredService<IBlockQuizzes>(), meanwhile);
        return await call(ActivatorUtilities.CreateInstance<PlacementQuizAnswers>(scope.ServiceProvider, quizzes));
    }

    private sealed class RacingQuizzes(IBlockQuizzes inner, Func<Task> meanwhile) : IBlockQuizzes
    {
        private bool raced;

        public async Task<bool> TrySaveAsync(CancellationToken cancellationToken)
        {
            if (!raced)
            {
                raced = true;
                await meanwhile();
            }

            return await inner.TrySaveAsync(cancellationToken);
        }

        public Task<BlockQuiz?> FindAsync(Guid blockId, BlockQuizKind kind, CancellationToken cancellationToken) =>
            inner.FindAsync(blockId, kind, cancellationToken);

        public Task<IReadOnlyList<(Attempt Attempt, Question Question)>> QuestionsOfAsync(Guid quizId, CancellationToken cancellationToken) =>
            inner.QuestionsOfAsync(quizId, cancellationToken);

        public Task<IReadOnlyList<Question>> DeliverableAsync(IReadOnlyCollection<Guid> questionIds, CancellationToken cancellationToken) =>
            inner.DeliverableAsync(questionIds, cancellationToken);

        public Task<bool> TryAddAsync(BlockQuiz quiz, IReadOnlyList<Attempt> attempts, CancellationToken cancellationToken) =>
            inner.TryAddAsync(quiz, attempts, cancellationToken);

        public Task<(BlockQuiz Quiz, IReadOnlyList<Attempt> Attempts)?> PlacementAsync(Guid learningGoalId, CancellationToken cancellationToken) =>
            inner.PlacementAsync(learningGoalId, cancellationToken);
    }

    private static async Task AssertConflictAsync(HttpResponseMessage response, string code, string title)
    {
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(Cancel);
        Assert.Equal((code, title), (problem.GetProperty("code").GetString(), problem.GetProperty("title").GetString()));
    }

    // Two single choice questions, the right option is 1.
    private async Task<Guid> AddTopicAsync(Guid? goal = null)
    {
        var topic = Guid.NewGuid();
        using var scope = service.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AssessmentDbContext>();
        db.KnownTopics.Add(KnownTopic.Create(_alice, topic, goal ?? _goal, hidden: false, isTopLevel: true));
        db.Questions.AddRange(Enumerable.Range(0, 2).Select(i => Question.Create(
            Guid.NewGuid(), _alice, topic, Guid.NewGuid(), 0, Guid.NewGuid(), $"Frage {i}", ["3", "4"], 1, "Zwei und zwei ist vier.", 1,
            "simulated", "questions-1", Seed.Now)));
        await db.SaveChangesAsync(Cancel);
        return topic;
    }

    private HttpClient ClientFor(string user)
    {
        var client = service.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Create(user));
        return client;
    }

    private async Task<HttpResponseMessage> PostAsync(string path, object body, string? user = null)
    {
        using var client = ClientFor(user ?? _alice);
        return await client.PostAsJsonAsync($"/quizzes/placement/{path}", body, Cancel);
    }

    private Task<HttpResponseMessage> AnswerAsync(Guid id, int option, int responseTimeMs = 0) =>
        PostAsync($"questions/{id}/answer", new { option, responseTimeMs });

    private async Task<QuizDto> LookAsync(Guid? goal = null)
    {
        using var client = ClientFor(_alice);
        return (await client.GetFromJsonAsync<QuizDto>($"/quizzes/placement?learningGoalId={goal ?? _goal}", Cancel))!;
    }

    private Task<QuizDto> OpenAsync(Guid? goal = null) => QuizAsync("", goal);

    private Task<QuizDto> FinishAsync() => QuizAsync("finish", null);

    private async Task<QuizDto> QuizAsync(string path, Guid? goal)
    {
        using var response = await PostAsync(path, new { learningGoalId = goal ?? _goal });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<QuizDto>(Cancel))!;
    }

    private int Tests() => Query(db => db.BlockQuizzes.IgnoreQueryFilters().Count(quiz => quiz.OwnerId == _alice));

    private List<AnswerRecorded> Records()
    {
        var subject = EventRoute.For(typeof(AnswerRecorded)).Subject;
        return [.. Query(db => db.Set<OutboxMessage>().AsNoTracking().Where(message => message.Subject == subject).Select(message => message.Payload).ToList())
            .Select(payload => JsonSerializer.Deserialize<AnswerRecorded>(payload, JsonSerializerOptions.Web)!)
            .Where(record => record.UserId == _alice)];
    }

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