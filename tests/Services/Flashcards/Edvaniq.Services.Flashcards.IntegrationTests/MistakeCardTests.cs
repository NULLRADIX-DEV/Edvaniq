using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

using Edvaniq.BuildingBlocks.Contracts;
using Edvaniq.BuildingBlocks.Messaging;
using Edvaniq.Services.Content.Contracts;
using Edvaniq.Services.Flashcards.Domain;
using Edvaniq.Services.Flashcards.Infrastructure;
using Edvaniq.Services.Knowledge.Contracts;
using Edvaniq.Testing;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Services.Flashcards.IntegrationTests;

// #450: a question answered wrong becomes a card when the user asks for it.
public sealed class MistakeCardTests(ServiceFactory service) : IClassFixture<ServiceFactory>
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private readonly string _alice = $"alice-{Guid.NewGuid():N}";

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task WrongAnswer_BecomesACard_WithAnswerExplanationAndSource()
    {
        var answer = service.Assessment.AddAnswer(_alice, " Was ist gerade? ", ["2", "4"]);
        using var client = ClientFor(_alice);

        using var response = await SaveAsync(client, answer.Id);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var saved = await SavedAsync(response);
        Assert.False(saved.AlreadySaved);
        Assert.Equal(
            new CardBody(
                saved.Card.Id, answer.Topic, "Was ist gerade?", "2\n4", "Die Lichtreaktion spaltet Wasser.",
                new SourceBody(answer.Document, answer.Section, "simulated", "questions-9")),
            saved.Card);
        Assert.Equal($"/cards/{saved.Card.Id}", response.Headers.Location?.ToString());
        Assert.Equal(saved.Card, await client.GetFromJsonAsync<CardBody>($"/cards/{saved.Card.Id}", Cancel));
        Assert.Equal((CardOrigin.Mistake, answer.Question), (Assert.Single(StoredOf(_alice)).Origin, StoredOf(_alice)[0].QuestionId));
    }

    // Another wrong answer to the same question too.
    [Fact]
    public async Task SameQuestionAgain_GivesTheFirstCard_AndSaysSo()
    {
        var first = service.Assessment.AddAnswer(_alice);
        var second = service.Assessment.AddAnswer(_alice, question: first.Question);
        using var client = ClientFor(_alice);
        using var saved = await SaveAsync(client, first.Id);

        using var again = await SaveAsync(client, first.Id);
        using var other = await SaveAsync(client, second.Id);

        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.OK), (again.StatusCode, other.StatusCode));
        var card = (await SavedAsync(saved)).Card;
        Assert.Equal(new SavedBody(card, true), await SavedAsync(again));
        Assert.Equal(new SavedBody(card, true), await SavedAsync(other));
        Assert.Single(StoredOf(_alice));
    }

    [Fact]
    public async Task SavesAtTheSameTime_LeaveOneCard()
    {
        var answer = service.Assessment.AddAnswer(_alice);
        using var client = ClientFor(_alice);

        var responses = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => SaveAsync(client, answer.Id)));

        Assert.Single(responses, response => response.StatusCode == HttpStatusCode.Created);
        Assert.Equal(3, responses.Count(response => response.StatusCode == HttpStatusCode.OK));
        Assert.Single(StoredOf(_alice));
    }

    [Fact]
    public async Task DeletedCard_CanBeSavedAgain()
    {
        var answer = service.Assessment.AddAnswer(_alice);
        using var client = ClientFor(_alice);
        using var saved = await SaveAsync(client, answer.Id);
        var first = (await SavedAsync(saved)).Card;
        using var deleted = await client.DeleteAsync($"/cards/{first.Id}", Cancel);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);

        using var again = await SaveAsync(client, answer.Id);

        Assert.Equal(HttpStatusCode.Created, again.StatusCode);
        Assert.NotEqual(first.Id, (await SavedAsync(again)).Card.Id);
    }

    // LearningEngine knows the review by the card's id, the answer on the question keeps counting
    [Fact]
    public async Task ChangedMistakeCard_ResetsTheCard_NotItsQuestion()
    {
        var answer = service.Assessment.AddAnswer(_alice);
        using var client = ClientFor(_alice);
        using var saved = await SaveAsync(client, answer.Id);
        var card = (await SavedAsync(saved)).Card;
        await service.AddKnownTopicAsync(_alice, card.TopicId);
        using var reviewed = await client.PostAsJsonAsync($"/cards/{card.Id}/reviews", new { number = 1, rating = "good", responseTimeMs = 0 }, Cancel);
        Assert.Equal(HttpStatusCode.OK, reviewed.StatusCode);

        await EditAsync(client, card, new { front = "Neue Frage", back = card.Back });

        var subject = EventRoute.For(typeof(Contracts.ItemFlagged)).Subject;
        var sent = Assert.Single(
            Query(db => db.Set<OutboxMessage>().Where(message => message.Subject == subject).Select(message => message.Payload).ToList())
                .Select(payload => JsonSerializer.Deserialize<Contracts.ItemFlagged>(payload, EventJson.Options)!),
            sent => sent.UserId == _alice);
        Assert.Equal((card.Id, card.TopicId), (sent.ItemId, sent.TopicId));
        Assert.NotEqual(answer.Question, sent.ItemId);
        Assert.NotNull(sent.ResetAt);
    }

    [Theory]
    [InlineData("notWrong", "Als Karte speichern geht nur bei falsch beantworteten Fragen.")]
    [InlineData("flagged", "Du hast diese Frage gemeldet. Sie lässt sich nicht als Karte speichern.")]
    public async Task RefusedAnswer_IsAConflict_WithAHint(string code, string hint)
    {
        var answer = service.Assessment.AddAnswer(_alice, refusal: code);
        using var client = ClientFor(_alice);

        using var response = await SaveAsync(client, answer.Id);

        await AssertConflictAsync(response, code, hint);
        Assert.Empty(StoredOf(_alice));
    }

    [Fact]
    public async Task FlaggedCard_IsNotGivenBack()
    {
        var answer = service.Assessment.AddAnswer(_alice);
        using var client = ClientFor(_alice);
        using var saved = await SaveAsync(client, answer.Id);
        using var flagged = await client.PostAsync($"/cards/{(await SavedAsync(saved)).Card.Id}/flag", null, Cancel);
        Assert.Equal(HttpStatusCode.NoContent, flagged.StatusCode);

        using var again = await SaveAsync(client, answer.Id);

        await AssertConflictAsync(again, "flagged", "Du hast diese Karte gemeldet. Wir prüfen sie noch.");
    }

    [Theory]
    [InlineData(501, 1)]
    [InlineData(1, 1001)]
    public async Task QuestionLongerThanACard_IsAConflict_WithAHint(int text, int right)
    {
        var answer = service.Assessment.AddAnswer(_alice, new string('a', text), [new string('b', right)]);
        using var client = ClientFor(_alice);

        using var response = await SaveAsync(client, answer.Id);

        await AssertConflictAsync(response, "tooLong", "Diese Frage ist zu lang für eine Karte.");
        Assert.Empty(StoredOf(_alice));
    }

    [Fact]
    public async Task LongestQuestion_StillFits()
    {
        var answer = service.Assessment.AddAnswer(_alice, new string('a', 500), [new string('b', 499), new string('c', 500)]);
        using var client = ClientFor(_alice);

        using var response = await SaveAsync(client, answer.Id);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    // All three go after Assessment looked and before the card is stored.
    [Theory]
    [InlineData("document")]
    [InlineData("topic")]
    [InlineData("user")]
    public async Task DocumentTopicOrUserDeletedMeanwhile_LeavesNoCard(string deleted)
    {
        var answer = service.Assessment.AddAnswer(_alice);
        service.Assessment.Meanwhile(answer.Id, () => deleted switch
        {
            "document" => DeliverAsync(new DocumentDeleted(_alice, answer.Document)),
            "topic" => DeliverAsync(new TopicsChanged(_alice, Guid.NewGuid(), Seed.Now, [], [], DeletedTopics: [new(answer.Topic, false)])),
            _ => ChangeAsync(db => db.Set<DeletedUser>().Add(DeletedUser.Of(_alice, Seed.Now))),
        });
        using var client = ClientFor(_alice);

        using var response = await SaveAsync(client, answer.Id);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Empty(StoredOf(_alice));
    }

    [Fact]
    public async Task DeletedDocument_TakesItsMistakeCardsAlong()
    {
        var (gone, kept) = (service.Assessment.AddAnswer(_alice), service.Assessment.AddAnswer(_alice));
        using var client = ClientFor(_alice);
        using var first = await SaveAsync(client, gone.Id);
        using var second = await SaveAsync(client, kept.Id);

        await DeliverAsync(new DocumentDeleted(_alice, gone.Document));

        Assert.Equal([kept.Question], StoredOf(_alice).Select(card => card.QuestionId!.Value));
    }

    [Fact]
    public async Task Explanation_ChangesOnItsOwn_StaysWhenLeftOut_AndGoesWhenEmpty()
    {
        var answer = service.Assessment.AddAnswer(_alice);
        using var client = ClientFor(_alice);
        using var saved = await SaveAsync(client, answer.Id);
        var card = (await SavedAsync(saved)).Card;
        using var reviewed = await client.PostAsJsonAsync($"/cards/{card.Id}/reviews", new { number = 1, rating = "good", responseTimeMs = 0 }, Cancel);

        Assert.Equal("Neu", await EditAsync(client, card, new { front = card.Front, back = card.Back, explanation = " Neu " }));
        Assert.Equal("Neu", await EditAsync(client, card, new { front = card.Front, back = "Ein anderer Stoff" }));
        Assert.Null(await EditAsync(client, card, new { front = card.Front, back = "Ein anderer Stoff", explanation = "" }));

        using var tooLong = await client.PutAsJsonAsync(
            $"/cards/{card.Id}", new { front = "Frage", back = "Antwort", explanation = new string('a', 4001) }, Cancel);
        Assert.Equal(HttpStatusCode.BadRequest, tooLong.StatusCode);
        Assert.Equal(
            "Die Erklärung ist zu lang. Erlaubt sind höchstens 4000 Zeichen.",
            (await JsonAsync(tooLong)).GetProperty("errors").GetProperty("explanation")[0].GetString());
    }

    // The gateway gives up after 8 seconds, the user should see our hint before that.
    [Theory]
    [InlineData(null)]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task AssessmentFailing_GivesAHint_InTime(HttpStatusCode? status)
    {
        var answer = service.Assessment.AddAnswer(_alice);
        if (status is { } code)
        {
            service.Assessment.Down(_alice, code);
        }
        else
        {
            service.Assessment.Hang(_alice);
        }

        using var client = ClientFor(_alice);
        var clock = Stopwatch.StartNew();

        using var response = await SaveAsync(client, answer.Id);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("Die Frage ist gerade nicht erreichbar. Versuch es gleich noch einmal.", (await JsonAsync(response)).GetProperty("title").GetString());
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), $"Took {clock.Elapsed}.");
        Assert.Empty(StoredOf(_alice));
    }

    [Fact]
    public async Task MissingAnswer_IsTurnedAway_WithoutAskingAssessment()
    {
        using var client = ClientFor(_alice);

        using var response = await client.PostAsJsonAsync("/cards/from-answer", new { }, Cancel);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(
            "Es fehlt die Antwort, aus der die Karte entstehen soll.",
            (await JsonAsync(response)).GetProperty("errors").GetProperty("answerId")[0].GetString());
        Assert.DoesNotContain(service.Assessment.Requests, request => request.User == _alice);
    }

    private static Task<HttpResponseMessage> SaveAsync(HttpClient client, Guid answerId) =>
        client.PostAsJsonAsync("/cards/from-answer", new { answerId }, Cancel);

    private static async Task<SavedBody> SavedAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<SavedBody>(Cancel))!;

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response) =>
        await response.Content.ReadFromJsonAsync<JsonElement>(Cancel);

    private static async Task<string?> EditAsync(HttpClient client, CardBody card, object body)
    {
        using var response = await client.PutAsJsonAsync($"/cards/{card.Id}", body, Cancel);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<CardBody>(Cancel))!.Explanation;
    }

    private static async Task AssertConflictAsync(HttpResponseMessage response, string code, string hint)
    {
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var problem = await JsonAsync(response);
        Assert.Equal((code, hint), (problem.GetProperty("code").GetString(), problem.GetProperty("detail").GetString()));
    }

    private async Task DeliverAsync<T>(T deletion)
    {
        var id = Guid.NewGuid();
        await service.Services.GetRequiredService<InMemoryTransport>().PublishAsync(
            new OutgoingMessage(EventRoute.For(typeof(T)).Subject, id, JsonSerializer.Serialize(deletion, EventJson.Options), null), Cancel);
        var deadline = DateTime.UtcNow + Timeout;
        while (Query(db => db.Set<InboxMessage>().Count(entry => entry.MessageId == id)) != 1)
        {
            Assert.True(DateTime.UtcNow < deadline, "The deletion was not handled.");
            await Task.Delay(100, Cancel);
        }
    }

    private async Task ChangeAsync(Action<FlashcardsDbContext> change)
    {
        using var scope = service.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FlashcardsDbContext>();
        change(db);
        await db.SaveChangesAsync(Cancel);
    }

    private List<Card> StoredOf(string user) => Query(db => db.Cards.IgnoreQueryFilters().AsNoTracking().Where(card => card.OwnerId == user).ToList());

    private T Query<T>(Func<FlashcardsDbContext, T> query)
    {
        using var scope = service.Services.CreateScope();
        return query(scope.ServiceProvider.GetRequiredService<FlashcardsDbContext>());
    }

    private HttpClient ClientFor(string user)
    {
        var client = service.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Create(user));
        return client;
    }

    private sealed record SavedBody(CardBody Card, bool AlreadySaved);

    private sealed record CardBody(Guid Id, Guid TopicId, string Front, string Back, string? Explanation, SourceBody? Source);

    private sealed record SourceBody(Guid DocumentId, Guid SectionId, string Model, string PromptVersion);
}