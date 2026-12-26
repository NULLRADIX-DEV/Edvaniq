using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

using Edvaniq.BuildingBlocks.Application;
using Edvaniq.BuildingBlocks.Messaging;
using Edvaniq.Services.Flashcards.Application;
using Edvaniq.Services.Flashcards.Contracts;
using Edvaniq.Services.Flashcards.Domain;
using Edvaniq.Services.Flashcards.Infrastructure;
using Edvaniq.SharedKernel;
using Edvaniq.Testing;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using CardRating = Edvaniq.Services.Flashcards.Domain.CardRating;

namespace Edvaniq.Services.Flashcards.IntegrationTests;

// #433: changing, suspending and deleting a card, with Knowledge behind the real client.
public sealed class EditCardTests(ServiceFactory service) : IClassFixture<ServiceFactory>
{
    private readonly string _alice = $"alice-{Guid.NewGuid():N}";

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("Neue Frage", "Antwort")]
    [InlineData("Frage", "Neue Antwort")]
    public async Task ChangedText_ResetsTheHistory(string front, string back)
    {
        var card = await AddLearnedCardAsync();
        using var client = ClientFor(_alice);

        using var response = await PutAsync(client, card.Id, new { front = $" {front} ", back });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var expected = new CardBody(card.Id, card.TopicId, front, back, null, 2, false);
        Assert.Equal(expected, await response.Content.ReadFromJsonAsync<CardBody>(Cancel));
        Assert.Equal(expected, await client.GetFromJsonAsync<CardBody>($"/cards/{card.Id}", Cancel));
        Assert.Equal((null, null, null, null, 1), Schedule(Stored(card.Id)!));
        Assert.Equal([card.Id], await DueAsync());
        AssertReset(card, Assert.Single(Sent(card.Id)));
    }

    [Fact]
    public async Task DeletedCard_TellsLearningEngineToForgetItsReviews()
    {
        var card = await AddLearnedCardAsync();
        using var client = ClientFor(_alice);

        using var deleted = await client.DeleteAsync($"/cards/{card.Id}", Cancel);

        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        AssertReset(card, Assert.Single(Sent(card.Id)));
    }

    [Fact]
    public async Task NothingNewToForget_SendsNothing()
    {
        var learned = await AddLearnedCardAsync();
        var neverReviewed = await service.AddCardAsync(_alice);
        var topic = service.Knowledge.AddTopic(_alice);
        using var client = ClientFor(_alice);

        using var spaces = await PutAsync(client, learned.Id, new { front = " Frage ", back = "Antwort\n" });
        using var explained = await PutAsync(client, learned.Id, new { front = "Frage", back = "Antwort", explanation = "Darum." });
        using var moved = await PutAsync(client, learned.Id, new { front = "Frage", back = "Antwort", topicId = topic });
        using var changed = await PutAsync(client, neverReviewed.Id, new { front = "Neue Frage", back = "Antwort" });
        using var deleted = await client.DeleteAsync($"/cards/{neverReviewed.Id}", Cancel);

        Assert.All(new[] { spaces, explained, moved, changed }, response => Assert.Equal(HttpStatusCode.OK, response.StatusCode));
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Empty(Sent(learned.Id));
        Assert.Empty(Sent(neverReviewed.Id));
    }

    [Fact]
    public async Task ChangedAgainOrDeleted_WithoutAReviewInBetween_SendsNoSecondReset()
    {
        var card = await AddLearnedCardAsync();
        using var client = ClientFor(_alice);

        using var first = await PutAsync(client, card.Id, new { front = "Neue Frage", back = "Antwort" });
        using var second = await PutAsync(client, card.Id, new { front = "Neuere Frage", back = "Antwort" });
        using var deleted = await client.DeleteAsync($"/cards/{card.Id}", Cancel);

        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Single(Sent(card.Id));
    }

    // The clock was set back after the review
    [Fact]
    public async Task Reset_IsNeverBeforeTheLastReview()
    {
        var reviewedAt = DateTime.UtcNow.AddHours(1);
        var card = await AddLearnedCardAsync(reviewedAt: reviewedAt);
        using var client = ClientFor(_alice);

        using var response = await PutAsync(client, card.Id, new { front = "Neue Frage", back = "Antwort" });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(Assert.Single(Sent(card.Id)).ResetAt >= reviewedAt.AddMicroseconds(-1));
    }

    [Fact]
    public async Task SameText_KeepsTheHistory()
    {
        var card = await AddLearnedCardAsync();
        using var client = ClientFor(_alice);

        using var response = await PutAsync(client, card.Id, new { front = "Frage\n", back = " Antwort" });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(Schedule(card), Schedule(Stored(card.Id)!));
    }

    [Fact]
    public async Task OtherDirection_StaysAsItIs_WhenOneIsChangedSuspendedOrDeleted()
    {
        var pair = await service.AddPairAsync(_alice);
        using var client = ClientFor(_alice);

        using var changed = await PutAsync(client, pair[0].Id, new { front = "Prismen", back = "prisms" });
        using var suspended = await client.PutAsync($"/cards/{pair[0].Id}/suspended", null, Cancel);
        using var deleted = await client.DeleteAsync($"/cards/{pair[0].Id}", Cancel);

        Assert.Equal(
            (HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.NoContent), (changed.StatusCode, suspended.StatusCode, deleted.StatusCode));
        Assert.Null(Stored(pair[0].Id));
        var other = Stored(pair[1].Id)!;
        Assert.Equal(("prism", "Prisma", false), (other.Front, other.Back, other.Suspended));
    }

    [Fact]
    public async Task SuspendedCard_IsNeitherDueNorRated_UntilItIsTakenUpAgain()
    {
        var card = await AddLearnedCardAsync();
        using var client = ClientFor(_alice);
        Assert.Equal([card.Id], await DueAsync());

        // Twice, a repeated request changes nothing.
        foreach (var _ in Enumerable.Range(0, 2))
        {
            using var suspended = await client.PutAsync($"/cards/{card.Id}/suspended", null, Cancel);
            Assert.Equal(HttpStatusCode.OK, suspended.StatusCode);
            Assert.True((await suspended.Content.ReadFromJsonAsync<CardBody>(Cancel))!.Suspended);
        }

        Assert.Empty(await DueAsync());
        Assert.Equal(HttpStatusCode.NotFound, await ReviewAsync(client, card.Id));
        Assert.Equal(Schedule(card), Schedule(Stored(card.Id)!));
        Assert.True((await client.GetFromJsonAsync<CardBody>($"/cards/{card.Id}", Cancel))!.Suspended);

        foreach (var _ in Enumerable.Range(0, 2))
        {
            using var resumed = await client.DeleteAsync($"/cards/{card.Id}/suspended", Cancel);
            Assert.Equal(HttpStatusCode.OK, resumed.StatusCode);
            Assert.False((await resumed.Content.ReadFromJsonAsync<CardBody>(Cancel))!.Suspended);
        }

        Assert.Equal([card.Id], await DueAsync());
        Assert.Equal(Schedule(card), Schedule(Stored(card.Id)!));
        Assert.Equal(HttpStatusCode.OK, await ReviewAsync(client, card.Id));
    }

    [Fact]
    public async Task DeletedCard_IsGone_WithItsAnswers()
    {
        var (card, kept) = (await AddLearnedCardAsync(), await AddLearnedCardAsync());
        using var client = ClientFor(_alice);

        using var deleted = await client.DeleteAsync($"/cards/{card.Id}", Cancel);
        using var again = await client.DeleteAsync($"/cards/{card.Id}", Cancel);
        using var read = await client.GetAsync($"/cards/{card.Id}", Cancel);

        Assert.Equal(
            (HttpStatusCode.NoContent, HttpStatusCode.NotFound, HttpStatusCode.NotFound), (deleted.StatusCode, again.StatusCode, read.StatusCode));
        Assert.Null(Stored(card.Id));
        Assert.Equal((0, 1), (AnswerCount(card.Id), AnswerCount(kept.Id)));
    }

    [Fact]
    public async Task CardOfAGoneTopic_IsDueAgainUnderANewOne_WithItsOldHistory()
    {
        var card = await AddLearnedCardAsync(topicKnown: false);
        var topic = service.Knowledge.AddTopic(_alice);
        using var client = ClientFor(_alice);
        Assert.Empty(await DueAsync());

        using var response = await PutAsync(client, card.Id, new { front = card.Front, back = card.Back, topicId = topic });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var stored = Stored(card.Id)!;
        Assert.Equal(topic, stored.TopicId);
        Assert.Equal(Schedule(card), Schedule(stored));
        Assert.Equal([card.Id], await DueAsync());
    }

    // Only a new topic is asked for, naming the current one is fine.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CardOfAGoneTopic_CanBeCorrected_WithoutAskingKnowledge(bool namesTopic)
    {
        var card = await AddLearnedCardAsync(topicKnown: false);
        service.Knowledge.Down(_alice, HttpStatusCode.ServiceUnavailable);
        using var client = ClientFor(_alice);

        using var response = await PutAsync(
            client, card.Id, new { front = "Neue Frage", back = "Antwort", topicId = namesTopic ? card.TopicId : (Guid?)null });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(("Neue Frage", card.TopicId), (Stored(card.Id)!.Front, Stored(card.Id)!.TopicId));
        Assert.DoesNotContain(service.Knowledge.Requests, request => request.User == _alice);
    }

    // A foreign topic gets the answer of one that doesn't exist.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ForeignOrMissingTopic_IsNotFound_AndChangesNothing(bool exists)
    {
        var card = await AddLearnedCardAsync();
        var topic = exists ? service.Knowledge.AddTopic($"bob-{Guid.NewGuid():N}") : Guid.NewGuid();
        using var client = ClientFor(_alice);

        using var response = await PutAsync(client, card.Id, new { front = "Neue Frage", back = "Antwort", topicId = topic });

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("topicNotFound", (await JsonAsync(response)).GetProperty("code").GetString());
        AssertUnchanged(card);
    }

    [Fact]
    public async Task HiddenTopic_IsAConflict_AndChangesNothing()
    {
        var card = await AddLearnedCardAsync();
        var topic = service.Knowledge.AddTopic(_alice, hidden: true);
        using var client = ClientFor(_alice);

        using var response = await PutAsync(client, card.Id, new { front = "Neue Frage", back = "Antwort", topicId = topic });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("topicHidden", (await JsonAsync(response)).GetProperty("code").GetString());
        AssertUnchanged(card);
    }

    [Fact]
    public async Task KnowledgeFailing_GivesAHint_AndChangesNothing()
    {
        var card = await AddLearnedCardAsync();
        var topic = service.Knowledge.AddTopic(_alice);
        service.Knowledge.Down(_alice, HttpStatusCode.ServiceUnavailable);
        using var client = ClientFor(_alice);

        using var response = await PutAsync(client, card.Id, new { front = "Neue Frage", back = "Antwort", topicId = topic });

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(
            "Die Themen sind gerade nicht erreichbar. Versuch es gleich noch einmal.", (await JsonAsync(response)).GetProperty("title").GetString());
        AssertUnchanged(card);
    }

    [Fact]
    public async Task EmptyText_IsTurnedAwayWithAHintPerField_AndChangesNothing()
    {
        var card = await AddLearnedCardAsync();
        using var client = ClientFor(_alice);

        using var response = await PutAsync(client, card.Id, new { front = " ", topicId = Guid.Empty });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var errors = (await JsonAsync(response)).GetProperty("errors");
        Assert.Equal(CardText.FrontMissing, errors.GetProperty("front")[0].GetString());
        Assert.Equal(CardText.BackMissing, errors.GetProperty("back")[0].GetString());
        Assert.Equal("Wähle ein Thema für die Karte.", errors.GetProperty("topicId")[0].GetString());
        AssertUnchanged(card);
    }

    [Fact]
    public async Task FlaggedCard_StaysPaused_WhenItsTextChanges()
    {
        var card = await AddLearnedCardAsync();
        using var client = ClientFor(_alice);
        using var flagged = await client.PostAsync($"/cards/{card.Id}/flag", null, Cancel);
        Assert.Equal(HttpStatusCode.NoContent, flagged.StatusCode);

        using var response = await PutAsync(client, card.Id, new { front = "Neue Frage", back = "Antwort" });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var stored = Stored(card.Id)!;
        Assert.Equal("Neue Frage", stored.Front);
        Assert.NotNull(stored.FlaggedAt);
        Assert.Empty(await DueAsync());
        var report = Assert.Single(Sent(card.Id), sent => sent.ResetAt is null);
        var reset = Assert.Single(Sent(card.Id), sent => sent.ResetAt is not null);
        AssertReset(card, reset);
        Assert.True(reset.ReleasedAt < report.FlaggedAt);
    }

    // Rated long ago, so it's due today.
    private async Task<Card> AddLearnedCardAsync(bool topicKnown = true, DateTime? reviewedAt = null)
    {
        var card = Card.Create(Guid.NewGuid(), _alice, Guid.NewGuid(), "Frage", "Antwort", Seed.Now.AddDays(-30));
        var answer = Answer.Give(card, CardRating.Good, 1200, null, reviewedAt ?? Seed.Now.AddDays(-30));
        using var scope = service.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FlashcardsDbContext>();
        db.Cards.Add(card);
        db.Answers.Add(answer);
        if (topicKnown)
        {
            db.KnownTopics.Add(KnownTopic.Create(_alice, card.TopicId, Guid.NewGuid(), hidden: false, Seed.Now));
        }

        await db.SaveChangesAsync(Cancel);
        return card;
    }

    private static void AssertReset(Card card, ItemFlagged sent)
    {
        Assert.Equal(new ItemFlagged(card.OwnerId, card.Id, card.TopicId, sent.FlaggedAt, sent.FlaggedAt, sent.ResetAt), sent);
        Assert.Equal(card.CreatedAt, sent.FlaggedAt, TimeSpan.FromMilliseconds(1));
        Assert.InRange(sent.ResetAt!.Value, DateTime.UtcNow.AddMinutes(-5), DateTime.UtcNow.AddMinutes(1));
    }

    private void AssertUnchanged(Card card)
    {
        Assert.Empty(Sent(card.Id));
        var stored = Stored(card.Id)!;
        Assert.Equal((card.TopicId, card.Front, card.Back, card.Version), (stored.TopicId, stored.Front, stored.Back, stored.Version));
        Assert.Equal(Schedule(card), Schedule(stored));
    }

    private static Task<HttpResponseMessage> PutAsync(HttpClient client, Guid card, object body) =>
        client.PutAsJsonAsync($"/cards/{card}", body, Cancel);

    private static async Task<HttpStatusCode> ReviewAsync(HttpClient client, Guid card)
    {
        using var response = await client.PostAsJsonAsync($"/cards/{card}/reviews", new { number = 2, rating = "good", responseTimeMs = 0 }, Cancel);
        return response.StatusCode;
    }

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response) =>
        await response.Content.ReadFromJsonAsync<JsonElement>(Cancel);

    private async Task<List<Guid>> DueAsync()
    {
        using var scope = service.Services.CreateScope();
        await using var db = new FlashcardsDbContext(
            scope.ServiceProvider.GetRequiredService<DbContextOptions<FlashcardsDbContext>>(), new FixedUser(_alice));
        return await db.DueCards(StudyDay.Of(DateTime.UtcNow)).Select(card => card.Id).ToListAsync(Cancel);
    }

    private Card? Stored(Guid id) => Query(db => db.Cards.IgnoreQueryFilters().AsNoTracking().SingleOrDefault(card => card.Id == id));

    private int AnswerCount(Guid cardId) => Query(db => db.Answers.IgnoreQueryFilters().Count(answer => answer.CardId == cardId));

    private List<ItemFlagged> Sent(Guid cardId)
    {
        var subject = EventRoute.For(typeof(ItemFlagged)).Subject;
        return [.. Query(db => db.Set<OutboxMessage>().AsNoTracking().Where(message => message.Subject == subject).Select(message => message.Payload).ToList())
            .Select(payload => JsonSerializer.Deserialize<ItemFlagged>(payload, JsonSerializerOptions.Web)!)
            .Where(sent => sent.ItemId == cardId)];
    }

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

    private static (double?, double?, DateOnly?, DateOnly?, int) Schedule(Card card) =>
        (card.Stability, card.Difficulty, card.LastReviewOn, card.DueOn, card.ReviewCount);

    private sealed record CardBody(Guid Id, Guid TopicId, string Front, string Back, DateOnly? DueOn, int NextReviewNumber, bool Suspended);

    private sealed class FixedUser(string id) : ICurrentUser
    {
        public string Id => id;
    }
}