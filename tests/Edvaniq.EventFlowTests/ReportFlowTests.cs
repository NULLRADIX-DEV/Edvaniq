using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using Edvaniq.BuildingBlocks.Messaging;
using Edvaniq.Services.Assessment.Contracts;
using Edvaniq.Services.Flashcards.Contracts;
using Edvaniq.Services.Planning.Contracts;
using Edvaniq.Testing;

using Microsoft.EntityFrameworkCore;

using AssessmentApplication = Edvaniq.Services.Assessment.Application;
using AssessmentDomain = Edvaniq.Services.Assessment.Domain;
using CardFlagged = Edvaniq.Services.Flashcards.Contracts.ItemFlagged;
using ContentDomain = Edvaniq.Services.Content.Domain;
using FlashcardsApplication = Edvaniq.Services.Flashcards.Application;
using FlashcardsDomain = Edvaniq.Services.Flashcards.Domain;
using LearningEngineDomain = Edvaniq.Services.LearningEngine.Domain;
using QuestionFlagged = Edvaniq.Services.Assessment.Contracts.ItemFlagged;

namespace Edvaniq.EventFlowTests;

// #480: a question, a card and a summary of one topic, reported over the services' own APIs
[Collection(FlowCollection.Name)]
public sealed class ReportFlowTests(FlowServices services) : IDisposable
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private readonly FlowSteps steps = new(services);

    private readonly string alice = $"alice-{Guid.NewGuid():N}";

    [Fact(Timeout = 180_000)]
    public async Task ReportedItems_ArePaused_AndOnlyAnswersToThemLeaveTheMastery()
    {
        var items = await ItemsAsync(TestContext.Current.CancellationToken);
        var introduced = await StandingAsync(items.Topic);
        items = await AnswerWrongAsync(items);
        await WaitForAsync(async () => (await StandingAsync(items.Topic)).Mastery < introduced.Mastery, "The answer did not lower the mastery.");
        var answered = await StandingAsync(items.Topic);

        await ReviewAsync(items.Card, "again");
        await WaitForAsync(async () => (await StandingAsync(items.Topic)).Mastery < answered.Mastery, "The review did not lower the mastery.");
        var reviewed = await StandingAsync(items.Topic);

        // Nobody answers a summary, so the mastery has nothing to give back
        Assert.Equal(HttpStatusCode.NoContent, await FlagSummaryAsync(alice, items));
        var summary = await SummaryAsync(items.Topic);
        Assert.Equal("flagged", summary.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, summary.GetProperty("text").ValueKind);
        Assert.Equal(reviewed, await StandingAsync(items.Topic));

        Assert.Equal(HttpStatusCode.NoContent, await FlagCardAsync(alice, items));
        Assert.Equal(HttpStatusCode.NotFound, await GetCardAsync(items.Card));
        await WaitForAsync(async () => await StandingAsync(items.Topic) == answered, "The review of the reported card still counts.");

        Assert.Equal(HttpStatusCode.NoContent, await FlagQuestionAsync(alice, items));
        Assert.False(IsPlayable(items.Question));
        await WaitForAsync(async () => await StandingAsync(items.Topic) == introduced, "The answer to the reported question still counts.");
        Assert.Equal(2, FlaggedInLearningEngine());
    }

    [Fact(Timeout = 180_000)]
    public async Task ReportedItems_ReachTheTeam_WithReasonAndContent_ButNotTheUser()
    {
        var items = await ItemsAsync(TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NoContent, await FlagQuestionAsync(alice, items, "wrong"));
        Assert.Equal(HttpStatusCode.NoContent, await FlagCardAsync(alice, items, "inappropriate"));
        Assert.Equal(HttpStatusCode.NoContent, await FlagSummaryAsync(alice, items, "wrong"));

        var question = Assert.Single(await services.QuestionReportsAsync(reports => reports.ListOpenAsync(Cancel)), report => report.QuestionId == items.Question);
        var card = Assert.Single(await services.CardReportsAsync(reports => reports.ListOpenAsync(Cancel)), report => report.CardId == items.Card);
        var summary = Assert.Single(await services.SummaryReportsAsync(reports => reports.ListOpenAsync(Cancel)), report => report.SummaryId == items.Summary);

        Assert.Equal(AssessmentDomain.ReportReason.Wrong, question.Reason);
        Assert.Equal(FlashcardsDomain.ReportReason.Inappropriate, card.Reason);
        Assert.Equal(ContentDomain.ReportReason.Wrong, summary.Reason);
        Assert.False(string.IsNullOrWhiteSpace(question.Text));
        Assert.False(string.IsNullOrWhiteSpace(card.Generated?.Front));
        Assert.False(string.IsNullOrWhiteSpace(summary.Text));
        Assert.All(
            from report in new[] { JsonSerializer.Serialize(question), JsonSerializer.Serialize(card), JsonSerializer.Serialize(summary) }
            from hidden in new[] { alice, $"{items.Topic:D}", $"{items.Document:D}" }
            select (report, hidden),
            entry => Assert.DoesNotContain(entry.hidden, entry.report, StringComparison.OrdinalIgnoreCase));
    }

    [Fact(Timeout = 180_000)]
    public async Task ReleasedItems_AreBack_AndCountAgain_UntilReportedOnceMore()
    {
        var items = await ItemsAsync(TestContext.Current.CancellationToken);
        var introduced = await StandingAsync(items.Topic);
        items = await AnswerWrongAsync(items);
        await WaitForAsync(async () => (await StandingAsync(items.Topic)).Mastery < introduced.Mastery, "The answer did not lower the mastery.");
        var answered = await StandingAsync(items.Topic);
        await ReviewAsync(items.Card, "again");
        await WaitForAsync(async () => (await StandingAsync(items.Topic)).Mastery < answered.Mastery, "The review did not lower the mastery.");
        var reviewed = await StandingAsync(items.Topic);
        Assert.Equal(HttpStatusCode.NoContent, await FlagQuestionAsync(alice, items));
        Assert.Equal(HttpStatusCode.NoContent, await FlagCardAsync(alice, items));
        Assert.Equal(HttpStatusCode.NoContent, await FlagSummaryAsync(alice, items));
        await WaitForAsync(async () => await StandingAsync(items.Topic) == introduced, "The reported items still count.");

        Assert.Equal(
            AssessmentApplication.ReleaseResult.Released, await services.QuestionReportsAsync(reports => reports.ReleaseAsync(items.Question, Cancel)));
        Assert.Equal(
            FlashcardsApplication.ReleaseResult.Released, await services.CardReportsAsync(reports => reports.ReleaseAsync(items.Card, Cancel)));
        Assert.True(await services.SummaryReportsAsync(reports => reports.ReleaseAsync(items.Summary, Cancel)));

        Assert.True(IsPlayable(items.Question));
        Assert.Equal(HttpStatusCode.OK, await GetCardAsync(items.Card));
        Assert.Equal("ready", (await SummaryAsync(items.Topic)).GetProperty("status").GetString());
        await WaitForAsync(async () => await StandingAsync(items.Topic) == reviewed, "The released items don't count again.");

        // The late flag comes last and must not win over the release
        await SendAgainNewestFirstAsync(6);
        Assert.Equal(reviewed, await StandingAsync(items.Topic));
        Assert.Equal(2, FlaggedInLearningEngine());
        Assert.Equal(0, StillFlaggedInLearningEngine());
        Assert.Equal(2, Records());

        Assert.Equal(HttpStatusCode.NoContent, await FlagQuestionAsync(alice, items));
        Assert.Equal(HttpStatusCode.NoContent, await FlagCardAsync(alice, items));
        Assert.False(IsPlayable(items.Question));
        Assert.Equal(HttpStatusCode.NotFound, await GetCardAsync(items.Card));
        await WaitForAsync(async () => await StandingAsync(items.Topic) == introduced, "The items reported once more still count.");
        Assert.Equal(2, StillFlaggedInLearningEngine());
    }

    // #481: the team's deletion sends no event, the earlier flag keeps the answers out for good
    [Fact(Timeout = 180_000)]
    public async Task ItemsTheTeamDeleted_NeverCountAgain()
    {
        var items = await ItemsAsync(TestContext.Current.CancellationToken);
        var introduced = await StandingAsync(items.Topic);
        items = await AnswerWrongAsync(items);
        await ReviewAsync(items.Card, "again");
        await WaitForAsync(() => Task.FromResult(Records() == 2), "LearningEngine has no learning records of the two answers.");
        Assert.NotEqual(introduced, await StandingAsync(items.Topic));
        Assert.Equal(HttpStatusCode.NoContent, await FlagQuestionAsync(alice, items));
        Assert.Equal(HttpStatusCode.NoContent, await FlagCardAsync(alice, items));
        await WaitForAsync(async () => await StandingAsync(items.Topic) == introduced, "The reported items still count.");

        Assert.True(await services.QuestionReportsAsync(reports => reports.DeleteAsync(items.Question, Cancel)));
        Assert.Equal(
            FlashcardsApplication.DeleteResult.Deleted, await services.CardReportsAsync(reports => reports.DeleteAsync(items.Card, Cancel)));

        Assert.False(IsPlayable(items.Question));
        Assert.Equal(HttpStatusCode.NotFound, await GetCardAsync(items.Card));
        await SendAgainNewestFirstAsync(4);
        Assert.Equal(introduced, await StandingAsync(items.Topic));
        Assert.Equal(2, StillFlaggedInLearningEngine());
        Assert.Equal(2, Records());
    }

    [Fact(Timeout = 180_000)]
    public async Task SomeoneElse_CannotReportAnyOfThem()
    {
        var items = await ItemsAsync(TestContext.Current.CancellationToken);
        items = await AnswerWrongAsync(items);
        await WaitForAsync(() => Task.FromResult(Records() == 1), "LearningEngine has no learning record of the answer.");
        var before = await StandingAsync(items.Topic);
        var bob = $"bob-{Guid.NewGuid():N}";

        Assert.Equal(HttpStatusCode.NotFound, await FlagQuestionAsync(bob, items));
        Assert.Equal(HttpStatusCode.NotFound, await FlagCardAsync(bob, items));
        Assert.Equal(HttpStatusCode.NotFound, await FlagSummaryAsync(bob, items));

        Assert.DoesNotContain(await services.QuestionReportsAsync(reports => reports.ListOpenAsync(Cancel)), report => report.QuestionId == items.Question);
        Assert.DoesNotContain(await services.CardReportsAsync(reports => reports.ListOpenAsync(Cancel)), report => report.CardId == items.Card);
        Assert.DoesNotContain(await services.SummaryReportsAsync(reports => reports.ListOpenAsync(Cancel)), report => report.SummaryId == items.Summary);
        Assert.All(new[] { alice, bob }, user =>
        {
            Assert.Equal(0, services.QueryAssessment(db => Sent(db, typeof(QuestionFlagged), user)));
            Assert.Equal(0, services.QueryFlashcards(db => Sent(db, typeof(CardFlagged), user)));
        });
        Assert.Equal("ready", (await SummaryAsync(items.Topic)).GetProperty("status").GetString());
        Assert.Equal(HttpStatusCode.OK, await GetCardAsync(items.Card));
        Assert.Equal(0, FlaggedInLearningEngine());
        Assert.Equal(before, await StandingAsync(items.Topic));
    }

    public void Dispose() => steps.Dispose();

    // An introduced topic of the default goal, the mastery only moves after the introduction
    private async Task<Items> ItemsAsync(CancellationToken cancellationToken)
    {
        var topics = await steps.TopicsWithQuestionsAsync(TestTokens.Create(alice), alice);
        var withMaterial = services.QueryKnowledge(db => db.TopicSections.IgnoreQueryFilters()
            .Where(section => topics.Contains(section.TopicId)).Select(section => section.TopicId).ToList());
        List<FlashcardsDomain.Card> Cards() => services.QueryFlashcards(db => db.Cards.IgnoreQueryFilters().AsNoTracking()
            .Where(card => card.OwnerId == alice && withMaterial.Contains(card.TopicId)).ToList());
        await WaitForAsync(() => Task.FromResult(Cards().Count > 0), "Flashcards took no generated card over.");
        var card = Cards()[0];
        var question = services.QueryAssessment(db => db.Questions.IgnoreQueryFilters().AsNoTracking()
            .First(question => question.OwnerId == alice && question.TopicId == card.TopicId));

        var completed = new SessionCompleted(alice, Guid.NewGuid(), DateTime.UtcNow.AddHours(-1), true, [card.TopicId]);
        await services.Broker.EnsureStreamAsync(new StreamSpec(EventRoute.StreamOf("planning"), EventRoute.SubjectsOf("planning")), cancellationToken);
        await services.Broker.PublishAsync(
            new OutgoingMessage(
                EventRoute.For(typeof(SessionCompleted)).Subject, Guid.NewGuid(), JsonSerializer.Serialize(completed, JsonSerializerOptions.Web)),
            cancellationToken);
        await WaitForAsync(
            () => Task.FromResult(services.QueryLearningEngine(db => db.TopicIntroductions.IgnoreQueryFilters().Any(entry => entry.OwnerId == alice))),
            "LearningEngine did not introduce the topic.");

        return new Items(card.TopicId, question.DocumentId, question.Id, card.Id, await NewSummaryAsync(card.TopicId));
    }

    private async Task<Guid> NewSummaryAsync(Guid topic)
    {
        using var content = Client(services.Content.CreateClient(), alice);
        using var requested = await content.PostAsync($"/topics/{topic}/summaries/short", null, Cancel);
        Assert.Equal(HttpStatusCode.Accepted, requested.StatusCode);
        await steps.WriteSummariesAsync(Cancel);
        var summary = services.QueryContent(db => db.TopicSummaries.IgnoreQueryFilters().AsNoTracking().Single(summary => summary.TopicId == topic));
        Assert.Equal(ContentDomain.SummaryStatus.Ready, summary.Status);
        return summary.Id;
    }

    // Any question of the topic, it stays the one the test reports
    private async Task<Items> AnswerWrongAsync(Items items)
    {
        using var assessment = Client(services.Assessment.CreateClient(), alice);
        using var asked = await assessment.PostAsJsonAsync("/attempts", new { topicId = items.Topic }, Cancel);
        Assert.Equal(HttpStatusCode.Created, asked.StatusCode);
        var attempt = await asked.Content.ReadFromJsonAsync<JsonElement>(Cancel);
        using var graded = await assessment.PostAsJsonAsync(
            $"/attempts/{attempt.GetProperty("id").GetGuid()}/answer", new { showSolution = true, responseTimeMs = 5000 }, Cancel);
        Assert.Equal(HttpStatusCode.OK, graded.StatusCode);
        return items with { Question = attempt.GetProperty("questionId").GetGuid() };
    }

    private async Task ReviewAsync(Guid card, string rating)
    {
        using var flashcards = Client(services.Flashcards.CreateClient(), alice);
        using var reviewed = await flashcards.PostAsJsonAsync($"/cards/{card}/reviews", new { number = 1, rating, responseTimeMs = 3000 }, Cancel);
        Assert.Equal(HttpStatusCode.OK, reviewed.StatusCode);
    }

    private Task<HttpStatusCode> FlagQuestionAsync(string user, Items items, string? reason = null) =>
        FlagAsync(services.Assessment.CreateClient(), user, $"/questions/{items.Question}/flag", reason);

    private Task<HttpStatusCode> FlagCardAsync(string user, Items items, string? reason = null) =>
        FlagAsync(services.Flashcards.CreateClient(), user, $"/cards/{items.Card}/flag", reason);

    private Task<HttpStatusCode> FlagSummaryAsync(string user, Items items, string? reason = null) =>
        FlagAsync(services.Content.CreateClient(), user, $"/topics/{items.Topic}/summaries/short/flag", reason);

    private static async Task<HttpStatusCode> FlagAsync(HttpClient service, string user, string path, string? reason)
    {
        using var client = Client(service, user);
        using var response = await client.PostAsJsonAsync(path, new { reason }, Cancel);
        return response.StatusCode;
    }

    private async Task<JsonElement> SummaryAsync(Guid topic)
    {
        using var content = Client(services.Content.CreateClient(), alice);
        return await content.GetFromJsonAsync<JsonElement>($"/topics/{topic}/summaries/short", Cancel);
    }

    private async Task<HttpStatusCode> GetCardAsync(Guid card)
    {
        using var flashcards = Client(services.Flashcards.CreateClient(), alice);
        using var response = await flashcards.GetAsync($"/cards/{card}", Cancel);
        return response.StatusCode;
    }

    private async Task<(int Mastery, string State)> StandingAsync(Guid topic)
    {
        using var learningEngine = Client(services.LearningEngine.CreateClient(), alice);
        var body = await learningEngine.GetFromJsonAsync<JsonElement>($"/mastery/{topic}", Cancel);
        return (body.GetProperty("mastery").GetInt32(), body.GetProperty("state").GetString()!);
    }

    private int Records() =>
        services.QueryLearningEngine(db => db.LearningRecords.IgnoreQueryFilters().Count(record => record.OwnerId == alice));

    private int FlaggedInLearningEngine() =>
        services.QueryLearningEngine(db => db.FlaggedItems.IgnoreQueryFilters().Count(item => item.OwnerId == alice));

    private int StillFlaggedInLearningEngine() =>
        services.QueryLearningEngine(db => db.FlaggedItems.IgnoreQueryFilters()
            .Where(item => item.OwnerId == alice).Count(LearningEngineDomain.FlaggedItem.IsFlagged));

    private bool IsPlayable(Guid question) =>
        services.QueryAssessment(db => db.PlayableQuestions.IgnoreQueryFilters().Any(entry => entry.Id == question));

    // Every answer, flag and release of the user, under new ids or the broker would drop them
    private async Task SendAgainNewestFirstAsync(int expected)
    {
        List<OutboxMessage> messages =
        [
            .. services.QueryAssessment(db => Messages(db, typeof(AnswerRecorded), alice).ToList()),
            .. services.QueryAssessment(db => Messages(db, typeof(QuestionFlagged), alice).ToList()),
            .. services.QueryFlashcards(db => Messages(db, typeof(CardReviewed), alice).ToList()),
            .. services.QueryFlashcards(db => Messages(db, typeof(CardFlagged), alice).ToList()),
        ];
        Assert.Equal(expected, messages.Count);
        foreach (var message in messages.OrderByDescending(message => message.Id))
        {
            var id = Guid.NewGuid();
            await services.Broker.PublishAsync(new OutgoingMessage(message.Subject, id, message.Payload), Cancel);
            await WaitForAsync(
                () => Task.FromResult(services.QueryLearningEngine(db => db.Set<InboxMessage>().Any(entry => entry.MessageId == id))),
                "LearningEngine did not handle the repeated event.");
        }
    }

    private static int Sent(DbContext db, Type type, string user) => Messages(db, type, user).Count();

    private static IQueryable<OutboxMessage> Messages(DbContext db, Type type, string user)
    {
        var subject = EventRoute.For(type).Subject;
        return db.Set<OutboxMessage>().AsNoTracking().Where(message => message.Subject == subject && message.Payload.Contains(user));
    }

    private static HttpClient Client(HttpClient client, string user) => FlowSteps.Client(client, TestTokens.Create(user));

    private static Task WaitForAsync(Func<Task<bool>> condition, string because) => FlowSteps.WaitForAsync(condition, because);

    private sealed record Items(Guid Topic, Guid Document, Guid Question, Guid Card, Guid Summary);
}