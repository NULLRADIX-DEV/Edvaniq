using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

using Edvaniq.BuildingBlocks.Messaging;
using Edvaniq.Services.Assessment.Api;
using Edvaniq.Services.Assessment.Contracts;
using Edvaniq.Services.Assessment.Domain;
using Edvaniq.Services.Assessment.Infrastructure;
using Edvaniq.Services.Content.Contracts;
using Edvaniq.Testing;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Services.Assessment.IntegrationTests;

// #478: the team releases a flagged question or deletes it
public sealed class ReportDecisionTests(ServiceFactory service) : IClassFixture<ServiceFactory>
{
    private static readonly string Subject = EventRoute.For(typeof(ItemFlagged)).Subject;

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Release_SendsTheReleaseOnce_AndRecordsTheDecision()
    {
        var alice = NewUser();
        var topic = await AddTopicAsync(alice);
        var question = await AddQuestionAsync(alice, topic);
        await FlagAsync(alice, question.Id, "wrong");
        var flaggedAt = Stored(question.Id)!.FlaggedAt!.Value;

        var (exitCode, output, error) = await service.RunReportsAsync("reports", "release", $"{question.Id}");

        Assert.Equal((ReportCommand.Ok, $"released {question.Id:D}", ""), (exitCode, output.Trim(), error));
        var stored = Stored(question.Id)!;
        Assert.Equal((null, null), (stored.FlaggedAt, stored.ReportReason));
        var decision = Assert.Single(Decisions(question.Id));
        Assert.Equal(
            (alice, ReportVerdict.Released, ReportReason.Wrong, flaggedAt),
            (decision.OwnerId, decision.Verdict, decision.Reason, decision.FlaggedAt));
        var release = Assert.Single(Sent(question.Id), sent => sent.ReleasedAt is not null);
        Assert.Equal((alice, topic, flaggedAt), (release.UserId, release.TopicId, release.FlaggedAt));
        Assert.Equal(decision.DecidedAt, release.ReleasedAt!.Value, TimeSpan.FromMilliseconds(1));
        Assert.DoesNotContain($"{question.Id:D}", (await service.RunReportsAsync("reports", "list")).Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ReleasedQuestion_IsAskedAgain_AndCountsInThePool()
    {
        var alice = NewUser();
        var topic = await AddTopicAsync(alice);
        var question = await AddQuestionAsync(alice, topic);
        await FlagAsync(alice, question.Id);
        using var client = ClientFor(alice);
        Assert.Equal(0, await PoolAsync(client, topic));

        await service.RunReportsAsync("reports", "release", $"{question.Id}");

        Assert.Equal(1, await PoolAsync(client, topic));
        using var asked = await client.PostAsJsonAsync("/attempts", new { topicId = topic }, Cancel);
        Assert.Equal(question.Id, (await asked.Content.ReadFromJsonAsync<JsonElement>(Cancel)).GetProperty("questionId").GetGuid());
        Assert.Equal([question.Id], (await OpenQuizAsync(client, topic, Guid.NewGuid())).Select(entry => entry.Question));
    }

    [Fact]
    public async Task ReleasedQuestion_IsBackInItsPlace_InAQuizAlreadyStarted()
    {
        var alice = NewUser();
        var topic = await AddTopicAsync(alice);
        for (var i = 0; i < 3; i++)
        {
            await AddQuestionAsync(alice, topic);
        }

        var block = Guid.NewGuid();
        using var client = ClientFor(alice);
        var quiz = await OpenQuizAsync(client, topic, block);
        await FlagAsync(alice, quiz[1].Question);
        Assert.Equal([quiz[0], quiz[2]], await OpenQuizAsync(client, topic, block));

        await service.RunReportsAsync("reports", "release", $"{quiz[1].Question}");

        Assert.Equal(quiz, await OpenQuizAsync(client, topic, block));
    }

    [Fact]
    public async Task FlaggedAgainAfterARelease_IsOpenAgain()
    {
        var alice = NewUser();
        var question = await AddQuestionAsync(alice, await AddTopicAsync(alice));
        await FlagAsync(alice, question.Id, "wrong");
        await service.RunReportsAsync("reports", "release", $"{question.Id}");

        await FlagAsync(alice, question.Id, "inappropriate");

        Assert.Contains($"{question.Id:D}", (await service.RunReportsAsync("reports", "list")).Output, StringComparison.Ordinal);
        Assert.Equal(ReportReason.Inappropriate, Stored(question.Id)!.ReportReason);
        var sent = Sent(question.Id);
        Assert.Equal(3, sent.Count);
        var latest = sent.MaxBy(flagged => flagged.ReleasedAt ?? flagged.FlaggedAt)!;
        Assert.Null(latest.ReleasedAt);
    }

    [Fact]
    public async Task ReleasedTwice_SendsTheSameTimesAgain_AndDecidesNothingNew()
    {
        var alice = NewUser();
        var question = await AddQuestionAsync(alice, await AddTopicAsync(alice));
        await FlagAsync(alice, question.Id);
        await service.RunReportsAsync("reports", "release", $"{question.Id}");

        var (exitCode, output, error) = await service.RunReportsAsync("reports", "release", $"{question.Id}");

        Assert.Equal((ReportCommand.Ok, $"already released, sent again {question.Id:D}", ""), (exitCode, output.Trim(), error));
        var releases = Sent(question.Id).Where(sent => sent.ReleasedAt is not null).ToList();
        Assert.Equal(2, releases.Count);
        Assert.Equal(releases[0], releases[1]);
        Assert.Single(Decisions(question.Id));
        Assert.Equal(ReportCommand.Refused, (await service.RunReportsAsync("reports", "delete", $"{question.Id}")).ExitCode);
    }

    // A release in the future stands for a clock set back since
    [Fact]
    public async Task FlagAfterARelease_IsLater_EvenWhenTheClockWasSetBack()
    {
        var alice = NewUser();
        var question = await AddQuestionAsync(alice, await AddTopicAsync(alice));
        await FlagAsync(alice, question.Id);
        var releasedAt = await ReleaseInTheFutureAsync(question.Id);

        await FlagAsync(alice, question.Id);

        Assert.True(Stored(question.Id)!.FlaggedAt > releasedAt);
        Assert.Equal(Stored(question.Id)!.FlaggedAt, Sent(question.Id).Max(sent => sent.FlaggedAt));
    }

    [Fact]
    public async Task Delete_TakesTheQuestionWithItsAttempts_InQuizAndReview_AndSendsNothing()
    {
        var alice = NewUser();
        var topic = await AddTopicAsync(alice);
        await AddQuestionAsync(alice, topic);
        await AddQuestionAsync(alice, topic);
        await AddQuestionAsync(alice, topic);
        var block = Guid.NewGuid();
        using var client = ClientFor(alice);
        var quiz = await OpenQuizAsync(client, topic, block);
        var review = await OpenReviewAsync(client, block, quiz.Select(entry => entry.Question));
        Assert.Equal(quiz.Select(entry => entry.Question), review.Select(entry => entry.Question));
        await AnswerAsync(client, quiz[0].Attempt);
        await FlagAsync(alice, quiz[0].Question, "inappropriate");
        await FlagAsync(alice, quiz[1].Question);

        var (exitCode, output, error) = await service.RunReportsAsync("reports", "delete", $"{quiz[0].Question}");
        await service.RunReportsAsync("reports", "delete", $"{quiz[1].Question}");

        Assert.Equal((ReportCommand.Ok, $"deleted {quiz[0].Question:D}", ""), (exitCode, output.Trim(), error));
        Assert.Equal([quiz[2]], await OpenQuizAsync(client, topic, block));
        Assert.Equal([review[2]], await OpenReviewAsync(client, block, [quiz[2].Question]));
        Assert.All(quiz.Take(2), gone =>
        {
            Assert.Null(Stored(gone.Question));
            Assert.Equal(0, Query(db => db.Attempts.IgnoreQueryFilters().Count(attempt => attempt.QuestionId == gone.Question)));
            Assert.Null(Assert.Single(Sent(gone.Question)).ReleasedAt);
        });
        var decision = Assert.Single(Decisions(quiz[0].Question));
        Assert.Equal((alice, ReportVerdict.Deleted, ReportReason.Inappropriate), (decision.OwnerId, decision.Verdict, decision.Reason));
    }

    [Fact]
    public async Task DeletedQuestion_DoesNotComeBack_WhenItsMessageComesAgain()
    {
        var alice = NewUser();
        var topic = await AddTopicAsync(alice);
        var document = Guid.NewGuid();
        var (deleted, kept) = (Item(document), Item(document));
        await DeliverAsync(new ItemsGenerated(alice, document, 0, [deleted], topic));
        await FlagAsync(alice, deleted.ItemId);
        await service.RunReportsAsync("reports", "delete", $"{deleted.ItemId}");

        await DeliverAsync(new ItemsGenerated(alice, document, 0, [deleted, kept], topic));

        Assert.Equal([kept.ItemId], Query(db => db.Questions.IgnoreQueryFilters().Where(question => question.OwnerId == alice).Select(question => question.Id).ToList()));
    }

    [Theory]
    [InlineData("release")]
    [InlineData("delete")]
    public async Task WithoutAnOpenReport_TheDecisionIsRefused_AndChangesNothing(string command)
    {
        var alice = NewUser();
        var topic = await AddTopicAsync(alice);
        var (unflagged, decided, handled) = (await AddQuestionAsync(alice, topic), await AddQuestionAsync(alice, topic), await AddQuestionAsync(alice, topic));
        await FlagAsync(alice, decided.Id);
        await service.RunReportsAsync("reports", "delete", $"{decided.Id}");
        await FlagAsync(alice, handled.Id);
        await MarkHandledAsync(handled.Id);

        foreach (var id in new[] { Guid.NewGuid(), unflagged.Id, decided.Id, handled.Id })
        {
            var (exitCode, output, error) = await service.RunReportsAsync("reports", command, $"{id}");

            Assert.Equal((ReportCommand.Refused, "", $"no open report {id:D}"), (exitCode, output, error.Trim()));
        }

        Assert.All(new[] { unflagged.Id, handled.Id }, id => Assert.NotNull(Stored(id)));
        Assert.Single(Decisions(decided.Id));
        Assert.Empty(Decisions(handled.Id));
    }

    [Fact]
    public async Task Decisions_AreForgottenAfterThirtyDays_OpenReportsStay()
    {
        var alice = NewUser();
        var topic = await AddTopicAsync(alice);
        var (old, deleted, recent, open) = (
            await AddQuestionAsync(alice, topic), await AddQuestionAsync(alice, topic),
            await AddQuestionAsync(alice, topic), await AddQuestionAsync(alice, topic));
        foreach (var (question, command) in new[] { (old, "release"), (deleted, "delete"), (recent, "release") })
        {
            await FlagAsync(alice, question.Id);
            await service.RunReportsAsync("reports", command, $"{question.Id}");
        }

        await FlagAsync(alice, open.Id);
        var limit = DateTime.UtcNow.AddDays(-ReportDecision.RetentionDays);
        await DecidedAtAsync(old.Id, limit.AddHours(-1));
        await DecidedAtAsync(deleted.Id, limit.AddHours(-1));
        await DecidedAtAsync(recent.Id, limit.AddHours(1));

        service.Services.GetRequiredService<ReportDecisionRetention>().RunOnce();

        Assert.Empty(Decisions(old.Id));
        Assert.Empty(Decisions(deleted.Id));
        Assert.Single(Decisions(recent.Id));
        Assert.NotNull(Stored(open.Id)!.FlaggedAt);
        await FlagAsync(alice, old.Id);
        var (_, output, _) = await service.RunReportsAsync("reports", "list");
        Assert.All(new[] { old, open }, question => Assert.Contains($"{question.Id:D}", output, StringComparison.Ordinal));
    }

    [Fact]
    public async Task DecisionsAtOnce_OnlyOneCounts()
    {
        var alice = NewUser();
        var question = await AddQuestionAsync(alice, await AddTopicAsync(alice));
        await FlagAsync(alice, question.Id);

        var results = await Task.WhenAll(
            new[] { "release", "delete", "release", "delete" }.Select(command => service.RunReportsAsync("reports", command, $"{question.Id}")));

        Assert.DoesNotContain(results, result => result.ExitCode == ReportCommand.Failed);
        Assert.Single(results, result => result.Output.StartsWith("released", StringComparison.Ordinal) || result.Output.StartsWith("deleted", StringComparison.Ordinal));
        var released = Assert.Single(Decisions(question.Id)).Verdict == ReportVerdict.Released;
        Assert.Equal(released, Stored(question.Id) is not null);
        Assert.Equal(released ? 1 : 0, Sent(question.Id).Where(sent => sent.ReleasedAt is not null).Distinct().Count());
    }

    private static string NewUser() => $"alice-{Guid.NewGuid():N}";

    private static GeneratedItem Item(Guid documentId) =>
        new(Guid.NewGuid(), ItemKind.Question, documentId, Guid.NewGuid(), "simulated", "questions-1",
            new GeneratedQuestion($"Frage {Guid.NewGuid():N}", ["Option A", "Option B"], 1, "Erklärung", 2));

    private async Task<Guid> AddTopicAsync(string user)
    {
        var topicId = Guid.NewGuid();
        await service.AddKnownTopicAsync(user, topicId);
        return topicId;
    }

    private async Task<Question> AddQuestionAsync(string user, Guid topicId)
    {
        var question = Question.Create(
            Guid.NewGuid(), user, topicId, Guid.NewGuid(), 0, Guid.NewGuid(), "Was ist 2 + 2?", ["3", "4"], 1, "Zwei und zwei ist vier.", 1,
            "simulated", "questions-1", Seed.Now);
        using var scope = service.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AssessmentDbContext>();
        db.Questions.Add(question);
        await db.SaveChangesAsync(Cancel);
        return question;
    }

    private async Task FlagAsync(string user, Guid questionId, string? reason = null)
    {
        using var client = ClientFor(user);
        using var response = await client.PostAsJsonAsync($"/questions/{questionId}/flag", new { reason }, Cancel);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    private static async Task AnswerAsync(HttpClient client, Guid attemptId)
    {
        using var response = await client.PostAsJsonAsync($"/attempts/{attemptId}/answer", new { option = 1, responseTimeMs = 0 }, Cancel);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static async Task<int> PoolAsync(HttpClient client, Guid topicId) =>
        (await client.GetFromJsonAsync<JsonElement>($"/question-pools/{topicId}", Cancel)).GetProperty("questions").GetInt32();

    private static async Task<List<(Guid Attempt, Guid Question)>> OpenQuizAsync(HttpClient client, Guid topicId, Guid blockId)
    {
        using var response = await client.PostAsJsonAsync("/quizzes", new { topicId, blockId, size = 3 }, Cancel);
        return await QuestionsAsync(response);
    }

    private static async Task<List<(Guid Attempt, Guid Question)>> OpenReviewAsync(HttpClient client, Guid blockId, IEnumerable<Guid> questionIds)
    {
        using var response = await client.PostAsJsonAsync("/quizzes/review", new { blockId, questionIds, refresh = Array.Empty<object>() }, Cancel);
        return await QuestionsAsync(response);
    }

    private static async Task<List<(Guid Attempt, Guid Question)>> QuestionsAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(Cancel);
        return [.. body.GetProperty("questions").EnumerateArray().Select(entry => (entry.GetProperty("id").GetGuid(), entry.GetProperty("questionId").GetGuid()))];
    }

    private async Task<DateTime> ReleaseInTheFutureAsync(Guid questionId)
    {
        using var scope = service.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AssessmentDbContext>();
        var question = await db.Questions.IgnoreQueryFilters().SingleAsync(question => question.Id == questionId, Cancel);
        var decision = ReportDecision.Of(question, ReportVerdict.Released, DateTime.UtcNow.AddHours(1));
        db.ReportDecisions.Add(decision);
        question.Release();
        await db.SaveChangesAsync(Cancel);
        return decision.DecidedAt;
    }

    private async Task DecidedAtAsync(Guid itemId, DateTime decidedAt)
    {
        using var scope = service.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<AssessmentDbContext>().ReportDecisions.IgnoreQueryFilters()
            .Where(decision => decision.ItemId == itemId)
            .ExecuteUpdateAsync(update => update.SetProperty(decision => decision.DecidedAt, decidedAt), Cancel);
    }

    // Like the old reports done left it
    private async Task MarkHandledAsync(Guid questionId)
    {
        using var scope = service.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<AssessmentDbContext>().Questions.IgnoreQueryFilters()
            .Where(question => question.Id == questionId)
            .ExecuteUpdateAsync(update => update.SetProperty(question => question.ReportHandledAt, Seed.Now), Cancel);
    }

    private async Task DeliverAsync(ItemsGenerated integrationEvent)
    {
        var id = Guid.NewGuid();
        await service.Services.GetRequiredService<InMemoryTransport>().PublishAsync(
            new OutgoingMessage(EventRoute.For(typeof(ItemsGenerated)).Subject, id, JsonSerializer.Serialize(integrationEvent, JsonSerializerOptions.Web), null),
            Cancel);
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (Query(db => db.Set<InboxMessage>().Count(entry => entry.MessageId == id)) == 0)
        {
            Assert.True(DateTime.UtcNow < deadline, "The questions were not handled.");
            await Task.Delay(100, Cancel);
        }
    }

    private Question? Stored(Guid id) => Query(db => db.Questions.IgnoreQueryFilters().AsNoTracking().SingleOrDefault(question => question.Id == id));

    private List<ReportDecision> Decisions(Guid itemId) =>
        Query(db => db.ReportDecisions.IgnoreQueryFilters().AsNoTracking().Where(decision => decision.ItemId == itemId).ToList());

    private List<ItemFlagged> Sent(Guid questionId) =>
        [.. Query(db => db.Set<OutboxMessage>().AsNoTracking().Where(message => message.Subject == Subject).Select(message => message.Payload).ToList())
            .Select(payload => JsonSerializer.Deserialize<ItemFlagged>(payload, JsonSerializerOptions.Web)!)
            .Where(flagged => flagged.ItemId == questionId)];

    private HttpClient ClientFor(string user)
    {
        var client = service.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Create(user));
        return client;
    }

    private T Query<T>(Func<AssessmentDbContext, T> query)
    {
        using var scope = service.Services.CreateScope();
        return query(scope.ServiceProvider.GetRequiredService<AssessmentDbContext>());
    }
}