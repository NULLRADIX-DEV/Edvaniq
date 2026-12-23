using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

using Edvaniq.BuildingBlocks.Messaging;
using Edvaniq.Services.Flashcards.Contracts;
using Edvaniq.Services.Flashcards.Domain;
using Edvaniq.Services.Flashcards.Infrastructure;
using Edvaniq.SharedKernel;
using Edvaniq.Testing;

using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using CardRating = Edvaniq.Services.Flashcards.Domain.CardRating;

namespace Edvaniq.Services.Flashcards.IntegrationTests;

// POST /cards/{id}/reviews against the real database. Tests share the clock, it only goes forward.
public sealed class ReviewTests(ReviewFactory service) : IClassFixture<ReviewFactory>
{
    private static readonly string Subject = EventRoute.For(typeof(CardReviewed)).Subject;

    private readonly string _alice = $"alice-{Guid.NewGuid():N}";

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("again", 0)]
    [InlineData("hard", 1)]
    [InlineData("good", 2)]
    [InlineData("easy", 8)]
    public async Task Review_SchedulesTheCard(string rating, int days)
    {
        var card = await AddCardAsync(_alice);
        using var client = ClientFor(_alice);
        var today = StudyDay.Of(service.Time.GetUtcNow().UtcDateTime);

        var reviewed = await ReviewedAsync(client, card.Id, 1, rating);

        Assert.Equal((card.Id, 1, rating, today.AddDays(days), 2), (reviewed.CardId, reviewed.Number, reviewed.Rating, reviewed.DueOn, reviewed.NextReviewNumber));
        var stored = await client.GetFromJsonAsync<CardBody>($"/cards/{card.Id}", Cancel);
        Assert.Equal(new CardBody(card.Id, today.AddDays(days), 2), stored);
    }

    [Fact]
    public async Task LearningRecord_HasEveryField()
    {
        var card = await AddCardAsync(_alice);
        var session = Guid.NewGuid();
        using var client = ClientFor(_alice);

        var reviewed = await ReviewedAsync(client, card.Id, 1, "good", responseTimeMs: 1200, session);

        var now = service.Time.GetUtcNow().UtcDateTime;
        var sent = Assert.Single(SentFor(card.Id));
        Assert.Equal(
            new CardReviewed(
                1, _alice, card.TopicId, card.Id, session, reviewed.Id, Correct: true, Difficulty: null, 1200, Confidence: null,
                Mode.Practice, sent.AnsweredAt, Contracts.CardRating.Good),
            sent);
        Assert.Equal(DateTimeKind.Utc, sent.AnsweredAt.Kind);
        Assert.InRange(now - sent.AnsweredAt, TimeSpan.Zero, TimeSpan.FromMilliseconds(1));
        var answer = Assert.Single(AnswersTo(card.Id));
        Assert.Equal((sent.AnswerId, sent.AnsweredAt, CardRating.Good), (answer.Id, answer.AnsweredAt, answer.Rating));
    }

    // Lost response, sent again. The other rating is a second tab that still shows the card.
    [Fact]
    public async Task SameReviewAgain_GivesTheStoredAnswer_WhateverItSays()
    {
        var card = await AddCardAsync(_alice);
        using var client = ClientFor(_alice);
        var first = await ReviewedAsync(client, card.Id, 1, "good");
        var schedule = ScheduleOf(card.Id);

        var again = await ReviewedAsync(client, card.Id, 1, "good");
        var otherTab = await ReviewedAsync(client, card.Id, 1, "again", responseTimeMs: 99);

        Assert.Equal(first, again);
        Assert.Equal(first, otherTab);
        Assert.Equal(schedule, ScheduleOf(card.Id));
        Assert.Single(AnswersTo(card.Id));
        Assert.Single(SentFor(card.Id));
    }

    [Fact]
    public async Task ReviewsAtTheSameTime_CountOnce()
    {
        var card = await AddCardAsync(_alice);
        using var client = ClientFor(_alice);
        string[] ratings = ["again", "easy", "good", "hard", "again", "easy"];

        var reviewed = await Task.WhenAll(ratings.Select(rating => ReviewedAsync(client, card.Id, 1, rating)));

        Assert.All(reviewed, each => Assert.Equal(reviewed[0], each));
        Assert.Equal(reviewed[0].Id, Assert.Single(AnswersTo(card.Id)).Id);
        Assert.Equal(reviewed[0].Id, Assert.Single(SentFor(card.Id)).AnswerId);
        Assert.Equal((reviewed[0].DueOn, 1), (ScheduleOf(card.Id).DueOn, ScheduleOf(card.Id).ReviewCount));
    }

    [Fact]
    public async Task NextReview_CountsOnItsOwn()
    {
        var card = await AddCardAsync(_alice);
        using var client = ClientFor(_alice);

        var first = await ReviewedAsync(client, card.Id, 1, "again");
        var second = await ReviewedAsync(client, card.Id, first.NextReviewNumber, "good");

        Assert.NotEqual(first.Id, second.Id);
        Assert.Equal([first.Id, second.Id], SentFor(card.Id).Select(sent => sent.AnswerId));

        // The first one again, though the card has moved on.
        Assert.Equal(first, await ReviewedAsync(client, card.Id, 1, "again"));
        Assert.Equal(second.DueOn, ScheduleOf(card.Id).DueOn);
    }

    [Fact]
    public async Task PausedCard_GivesItsStoredAnswer_ButTakesNoNewOne()
    {
        var card = await AddCardAsync(_alice);
        using var client = ClientFor(_alice);
        var first = await ReviewedAsync(client, card.Id, 1, "good");
        await HideTopicAsync(card.TopicId);

        Assert.Equal(first, await ReviewedAsync(client, card.Id, 1, "good"));
        using var next = await PostAsync(client, card.Id, new { number = 2, rating = "good", responseTimeMs = 0 });

        Assert.Equal(HttpStatusCode.NotFound, next.StatusCode);
        Assert.Single(SentFor(card.Id));
    }

    [Fact]
    public async Task FlaggedCard_GivesItsStoredAnswer_ButTakesNoNewOne()
    {
        var card = await AddCardAsync(_alice);
        using var client = ClientFor(_alice);
        var first = await ReviewedAsync(client, card.Id, 1, "good");
        using var flagged = await client.PostAsync($"/cards/{card.Id}/flag", null, Cancel);
        Assert.Equal(HttpStatusCode.NoContent, flagged.StatusCode);

        Assert.Equal(first, await ReviewedAsync(client, card.Id, 1, "good"));
        using var next = await PostAsync(client, card.Id, new { number = 2, rating = "good", responseTimeMs = 0 });

        Assert.Equal(HttpStatusCode.NotFound, next.StatusCode);
        Assert.Equal(1, ScheduleOf(card.Id).ReviewCount);
        Assert.Single(SentFor(card.Id));
    }

    [Fact]
    public async Task ForeignCard_IsNotFound_AndStaysAsItIs()
    {
        var card = await AddCardAsync(_alice);
        using var bob = ClientFor($"bob-{Guid.NewGuid():N}");

        using var response = await PostAsync(bob, card.Id, new { number = 1, rating = "good", responseTimeMs = 0 });

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal((null, 0), (ScheduleOf(card.Id).DueOn, ScheduleOf(card.Id).ReviewCount));
        Assert.Empty(AnswersTo(card.Id));
        Assert.Empty(SentFor(card.Id));
    }

    [Theory]
    [InlineData(null, "good", 0, "number")]
    [InlineData(0, "good", 0, "number")]
    [InlineData(2, "good", 0, "number")]
    [InlineData(1, "Good", 0, "rating")]
    [InlineData(1, "3", 0, "rating")]
    [InlineData(1, null, 0, "rating")]
    [InlineData(1, "good", -1, "responseTimeMs")]
    [InlineData(1, "good", null, "responseTimeMs")]
    public async Task InvalidReview_IsTurnedAway(int? number, string? rating, int? responseTimeMs, string field)
    {
        var card = await AddCardAsync(_alice);
        using var client = ClientFor(_alice);

        using var response = await PostAsync(client, card.Id, new { number, rating, responseTimeMs });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var errors = (await response.Content.ReadFromJsonAsync<JsonElement>(Cancel)).GetProperty("errors");
        Assert.Equal([field], errors.EnumerateObject().Select(error => error.Name));
        Assert.Empty(AnswersTo(card.Id));
    }

    [Fact]
    public async Task OldAnswers_Go_AndTheirNumbersAreNeverRatedAgain()
    {
        var card = await AddCardAsync(_alice);
        using var client = ClientFor(_alice);
        await ReviewedAsync(client, card.Id, 1, "good");
        service.Time.Advance(TimeSpan.FromDays(Answer.RetentionDays) - TimeSpan.FromHours(1));
        await ReviewedAsync(client, card.Id, 2, "good");
        var schedule = ScheduleOf(card.Id);

        service.Services.GetRequiredService<AnswerRetention>().RunOnce(Cancel);
        Assert.Equal([1, 2], AnswersTo(card.Id).Select(answer => answer.Number));
        service.Time.Advance(TimeSpan.FromHours(2));
        service.Services.GetRequiredService<AnswerRetention>().RunOnce(Cancel);
        Assert.Equal([2], AnswersTo(card.Id).Select(answer => answer.Number));

        using var late = await PostAsync(client, card.Id, new { number = 1, rating = "again", responseTimeMs = 0 });

        Assert.Equal(HttpStatusCode.Conflict, late.StatusCode);
        var problem = await late.Content.ReadFromJsonAsync<JsonElement>(Cancel);
        Assert.Equal("reviewExpired", problem.GetProperty("code").GetString());
        Assert.Equal(schedule, ScheduleOf(card.Id));
        Assert.Equal(2, SentFor(card.Id).Count);
        await ReviewedAsync(client, card.Id, 3, "good");
    }

    private async Task<Card> AddCardAsync(string owner)
    {
        var card = Card.Create(Guid.NewGuid(), owner, Guid.NewGuid(), "Frage", "Antwort", Seed.Now);
        using var scope = service.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FlashcardsDbContext>();
        db.Cards.Add(card);
        db.KnownTopics.Add(KnownTopic.Create(owner, card.TopicId, Guid.NewGuid(), hidden: false, Seed.Now));
        await db.SaveChangesAsync(Cancel);
        return card;
    }

    private async Task HideTopicAsync(Guid topicId)
    {
        using var scope = service.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FlashcardsDbContext>();
        var topic = await db.KnownTopics.IgnoreQueryFilters().SingleAsync(entry => entry.TopicId == topicId, Cancel);
        topic.Update(topic.LearningGoalId, hidden: true, Seed.Now.AddSeconds(1));
        await db.SaveChangesAsync(Cancel);
    }

    private static Task<HttpResponseMessage> PostAsync(HttpClient client, Guid card, object body) =>
        client.PostAsJsonAsync($"/cards/{card}/reviews", body, Cancel);

    private static async Task<ReviewBody> ReviewedAsync(
        HttpClient client, Guid card, int number, string rating, int responseTimeMs = 0, Guid? sessionId = null)
    {
        using var response = await PostAsync(client, card, new { number, rating, responseTimeMs, sessionId });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<ReviewBody>(Cancel))!;
    }

    private (double? Stability, double? Difficulty, DateOnly? DueOn, int ReviewCount) ScheduleOf(Guid cardId)
    {
        var card = Query(db => db.Cards.IgnoreQueryFilters().Single(card => card.Id == cardId));
        return (card.Stability, card.Difficulty, card.DueOn, card.ReviewCount);
    }

    private List<Answer> AnswersTo(Guid cardId) =>
        Query(db => db.Answers.IgnoreQueryFilters().Where(answer => answer.CardId == cardId).OrderBy(answer => answer.Number).ToList());

    // In the order they were stored.
    private List<CardReviewed> SentFor(Guid cardId) =>
        [.. Query(db => db.Set<OutboxMessage>().Where(message => message.Subject == Subject).OrderBy(message => message.Id).Select(message => message.Payload).ToList())
            .Select(payload => JsonSerializer.Deserialize<CardReviewed>(payload, JsonSerializerOptions.Web)!)
            .Where(sent => sent.ItemId == cardId)];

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

    private sealed record ReviewBody(Guid Id, Guid CardId, int Number, string Rating, DateOnly DueOn, int NextReviewNumber);

    private sealed record CardBody(Guid Id, DateOnly? DueOn, int NextReviewNumber);
}

// The service with a clock the tests move.
public sealed class ReviewFactory(MySqlTestServer mysql) : ServiceFactory(mysql)
{
    public TestTime Time { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(services => services.AddSingleton<TimeProvider>(Time));
    }
}