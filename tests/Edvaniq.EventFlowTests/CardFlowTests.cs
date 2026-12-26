using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using Edvaniq.BuildingBlocks.Messaging;
using Edvaniq.Services.Content.Contracts;
using Edvaniq.Services.Flashcards.Contracts;
using Edvaniq.Services.Planning.Contracts;
using Edvaniq.Services.Planning.Domain;
using Edvaniq.SharedKernel;
using Edvaniq.Testing;

using Microsoft.EntityFrameworkCore;

using CardFlagged = Edvaniq.Services.Flashcards.Contracts.ItemFlagged;
using QuestionFlagged = Edvaniq.Services.Assessment.Contracts.ItemFlagged;

namespace Edvaniq.EventFlowTests;

// Reviews and flags over the services' own APIs, NATS carries them to the mastery.
[Collection(FlowCollection.Name)]
public sealed class CardFlowTests(FlowServices services)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private readonly string _alice = $"alice-{Guid.NewGuid():N}";

    [Fact]
    public async Task ReviewedCard_RaisesTheMastery_OnceEvenWhenSentTwice()
    {
        var topic = await IntroducedTopicAsync();
        var before = await StandingAsync(topic);

        await ReviewNewCardAsync(topic, "good");

        await WaitForAsync(async () => (await StandingAsync(topic)).Mastery > before.Mastery, "The review did not raise the mastery.");
        var after = await StandingAsync(topic);
        await SendAgainAsync(services.QueryFlashcards(db => Sent(db, typeof(CardReviewed))));
        Assert.Equal(after, await StandingAsync(topic));
        Assert.Equal(1, Records());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ChangedOrDeletedCard_TakesItsReviewsOutOfTheMastery(bool deleted)
    {
        var topic = await IntroducedTopicAsync();
        var before = await StandingAsync(topic);
        var card = await ReviewNewCardAsync(topic, "again");
        await WaitForAsync(async () => (await StandingAsync(topic)).Mastery < before.Mastery, "The review did not lower the mastery.");
        using var flashcards = Client(services.Flashcards.CreateClient());

        using var changed = deleted
            ? await flashcards.DeleteAsync($"/cards/{card}", Cancel)
            : await flashcards.PutAsJsonAsync($"/cards/{card}", new { front = "Neue Frage", back = "Antwort" }, Cancel);

        Assert.True(changed.IsSuccessStatusCode);
        await AssertOutOfTheMasteryAsync(topic, before, services.QueryFlashcards(db => Sent(db, typeof(CardFlagged))));
        if (deleted)
        {
            return;
        }

        using var again = await flashcards.PostAsJsonAsync($"/cards/{card}/reviews", new { number = 2, rating = "good", responseTimeMs = 3000 }, Cancel);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        await WaitForAsync(async () => (await StandingAsync(topic)).Mastery > before.Mastery, "The review of the new text does not count.");
    }

    [Fact]
    public async Task FlaggedCard_IsPaused_AndItsReviewLeavesTheMastery()
    {
        var topic = await IntroducedTopicAsync();
        var before = await StandingAsync(topic);
        var card = await ReviewNewCardAsync(topic, "again");
        await WaitForAsync(async () => (await StandingAsync(topic)).Mastery < before.Mastery, "The review did not lower the mastery.");
        using var flashcards = Client(services.Flashcards.CreateClient());

        using var flagged = await flashcards.PostAsync($"/cards/{card}/flag", null, Cancel);

        Assert.Equal(HttpStatusCode.NoContent, flagged.StatusCode);
        using var paused = await flashcards.GetAsync($"/cards/{card}", Cancel);
        Assert.Equal(HttpStatusCode.NotFound, paused.StatusCode);
        await AssertOutOfTheMasteryAsync(topic, before, services.QueryFlashcards(db => Sent(db, typeof(CardFlagged))));
    }

    [Fact]
    public async Task FlaggedQuestion_IsPaused_AndItsAnswerLeavesTheMastery()
    {
        var topic = await IntroducedTopicAsync();
        await AddQuestionAsync(topic);
        var before = await StandingAsync(topic);
        using var assessment = Client(services.Assessment.CreateClient());
        using var asked = await assessment.PostAsJsonAsync("/attempts", new { topicId = topic }, Cancel);
        Assert.Equal(HttpStatusCode.Created, asked.StatusCode);
        var attempt = await asked.Content.ReadFromJsonAsync<JsonElement>(Cancel);
        using var answered = await assessment.PostAsJsonAsync(
            $"/attempts/{attempt.GetProperty("id").GetGuid()}/answer", new { showSolution = true, responseTimeMs = 5000 }, Cancel);
        Assert.Equal(HttpStatusCode.OK, answered.StatusCode);
        await WaitForAsync(async () => (await StandingAsync(topic)).Mastery < before.Mastery, "The answer did not lower the mastery.");

        using var flagged = await assessment.PostAsync($"/questions/{attempt.GetProperty("questionId").GetGuid()}/flag", null, Cancel);

        Assert.Equal(HttpStatusCode.NoContent, flagged.StatusCode);
        using var paused = await assessment.PostAsJsonAsync("/attempts", new { topicId = topic }, Cancel);
        Assert.Equal(HttpStatusCode.Conflict, paused.StatusCode);
        await AssertOutOfTheMasteryAsync(topic, before, services.QueryAssessment(db => Sent(db, typeof(QuestionFlagged))));
    }

    // #449
    [Fact]
    public async Task CompletedGoal_TakesItsCardsOutOfToday_UntilItGetsANewDate()
    {
        var goal = AddGoalAfterItsExam();
        var topic = await IntroducedTopicAsync(goal);
        var card = await ReviewNewCardAsync(topic, "again");
        using var planning = Client(services.Planning.CreateClient());
        var before = Assert.Single(await TodaysCardsAsync());
        Assert.Equal(card, before.GetProperty("id").GetGuid());

        using var completed = await planning.PutAsync($"/learning-goals/{goal}/completed", null, Cancel);
        Assert.Equal(HttpStatusCode.OK, completed.StatusCode);
        Assert.Empty(await TodaysCardsAsync());

        using var reopened = await planning.PutAsJsonAsync(
            $"/learning-goals/{goal}", new { name = "Bio", examType = "Klausur", examDate = Today.AddDays(10) }, Cancel);
        Assert.Equal(HttpStatusCode.OK, reopened.StatusCode);
        Assert.Equal(before.GetRawText(), Assert.Single(await TodaysCardsAsync()).GetRawText());
    }

    private static DateOnly Today => StudyDay.Of(DateTime.UtcNow);

    // Straight into the database, the API takes no exam in the past.
    private Guid AddGoalAfterItsExam()
    {
        var fields = new LearningGoalFields(
            LearningGoalKind.ExamPreparation, "Bio", null, Today.AddDays(-1), null, LearningGoalFields.DefaultOutputLanguage, null);
        var goal = LearningGoal.Create(Guid.NewGuid(), _alice, fields, DateTime.UtcNow);
        services.QueryPlanning(db =>
        {
            db.LearningGoals.Add(goal);
            return db.SaveChanges();
        });
        return goal.Id;
    }

    private async Task<List<JsonElement>> TodaysCardsAsync()
    {
        using var flashcards = Client(services.Flashcards.CreateClient());
        return [.. (await flashcards.GetFromJsonAsync<JsonElement>("/cards/today", Cancel)).GetProperty("cards").EnumerateArray()];
    }

    // The answer stays stored, it only stops counting.
    private async Task AssertOutOfTheMasteryAsync(Guid topic, (int Mastery, string State) before, OutboxMessage flag)
    {
        await WaitForAsync(async () => await StandingAsync(topic) == before, "The item still counts.");
        await SendAgainAsync(flag);
        Assert.Equal(before, await StandingAsync(topic));
        Assert.Equal(1, Records());
        Assert.Equal(1, services.QueryLearningEngine(db => db.FlaggedItems.IgnoreQueryFilters().Count(item => item.OwnerId == _alice)));
    }

    // Mastery only moves once the unit of the topic is done.
    private async Task<Guid> IntroducedTopicAsync(Guid? goal = null)
    {
        await PublishAsync("content", new DocumentAnalyzed(_alice, Guid.NewGuid(), [new TopicSuggestion("Zelle", null, [Guid.NewGuid()])], goal));
        await WaitForAsync(() => Task.FromResult(Topics().Count == 1), "Knowledge did not take the topic over.");
        var topic = Topics()[0];
        foreach (var receiver in services.Receivers)
        {
            await WaitForAsync(() => Task.FromResult(receiver.KnownTopics(_alice).Count == 1), $"{receiver} did not take the topic over.");
        }

        await PublishAsync("planning", new SessionCompleted(_alice, Guid.NewGuid(), DateTime.UtcNow.AddHours(-1), true, [topic]));
        await WaitForAsync(
            () => Task.FromResult(services.QueryLearningEngine(db => db.TopicIntroductions.IgnoreQueryFilters().Any(entry => entry.OwnerId == _alice))),
            "LearningEngine did not introduce the topic.");
        return topic;
    }

    private List<Guid> Topics() =>
        services.QueryKnowledge(db => db.Topics.IgnoreQueryFilters().Where(topic => topic.OwnerId == _alice).Select(topic => topic.Id).ToList());

    private async Task<Guid> ReviewNewCardAsync(Guid topicId, string rating)
    {
        using var flashcards = Client(services.Flashcards.CreateClient());
        using var created = await flashcards.PostAsJsonAsync("/cards", new { topicId, front = "Frage", back = "Antwort" }, Cancel);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var card = (await created.Content.ReadFromJsonAsync<JsonElement>(Cancel)).GetProperty("cards")[0].GetProperty("id").GetGuid();
        using var reviewed = await flashcards.PostAsJsonAsync($"/cards/{card}/reviews", new { number = 1, rating, responseTimeMs = 3000 }, Cancel);
        Assert.Equal(HttpStatusCode.OK, reviewed.StatusCode);
        return card;
    }

    private async Task AddQuestionAsync(Guid topic)
    {
        var document = Guid.NewGuid();
        var question = new GeneratedQuestion("Was spaltet Licht?", ["Wasser", "Zucker", "Sauerstoff"], 0, "Licht spaltet Wasser.", 2);
        await PublishAsync("content", new ItemsGenerated(
            _alice, document, 0, [new GeneratedItem(Guid.NewGuid(), ItemKind.Question, document, Guid.NewGuid(), "sim", "questions-1", question)], topic));
        await WaitForAsync(
            () => Task.FromResult(services.QueryAssessment(db => db.Questions.IgnoreQueryFilters().Any(entry => entry.OwnerId == _alice))),
            "Assessment did not take the question over.");
    }

    private async Task<(int Mastery, string State)> StandingAsync(Guid topic)
    {
        using var learningEngine = Client(services.LearningEngine.CreateClient());
        var body = await learningEngine.GetFromJsonAsync<JsonElement>($"/mastery/{topic}", Cancel);
        return (body.GetProperty("mastery").GetInt32(), body.GetProperty("state").GetString()!);
    }

    private int Records() =>
        services.QueryLearningEngine(db => db.LearningRecords.IgnoreQueryFilters().Count(record => record.OwnerId == _alice));

    private OutboxMessage Sent(DbContext db, Type type)
    {
        var subject = EventRoute.For(type).Subject;
        return db.Set<OutboxMessage>().AsNoTracking().Single(message => message.Subject == subject && message.Payload.Contains(_alice));
    }

    // Under a new id, or the broker would drop it.
    private async Task SendAgainAsync(OutboxMessage message)
    {
        var id = Guid.NewGuid();
        await services.Broker.PublishAsync(new OutgoingMessage(message.Subject, id, message.Payload), Cancel);
        await WaitForAsync(
            () => Task.FromResult(services.QueryLearningEngine(db => db.Set<InboxMessage>().Any(entry => entry.MessageId == id))),
            "LearningEngine did not handle the repeated event.");
    }

    private async Task PublishAsync<TEvent>(string sender, TEvent integrationEvent)
        where TEvent : notnull
    {
        await services.Broker.EnsureStreamAsync(new StreamSpec(EventRoute.StreamOf(sender), EventRoute.SubjectsOf(sender)), Cancel);
        await services.Broker.PublishAsync(
            new OutgoingMessage(
                EventRoute.For(typeof(TEvent)).Subject, Guid.NewGuid(), JsonSerializer.Serialize(integrationEvent, JsonSerializerOptions.Web)),
            Cancel);
    }

    private HttpClient Client(HttpClient client) => FlowSteps.Client(client, TestTokens.Create(_alice));

    private static Task WaitForAsync(Func<Task<bool>> condition, string because) => FlowSteps.WaitForAsync(condition, because);
}