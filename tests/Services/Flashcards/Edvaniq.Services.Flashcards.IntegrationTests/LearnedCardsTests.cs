using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;

using Edvaniq.Services.Flashcards.Domain;
using Edvaniq.Services.Flashcards.Infrastructure;
using Edvaniq.Testing;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Services.Flashcards.IntegrationTests;

// #1317: GET /cards/learned, for the result of a session
public sealed class LearnedCardsTests(ServiceFactory service) : IClassFixture<ServiceFactory>
{
    private readonly string _alice = $"alice-{Guid.NewGuid():N}";

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task EachCard_CountsOnce_OverAllSessionsNamed()
    {
        var (first, second, other) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var (again, easy, elsewhere, alone) = (await CardAsync(), await CardAsync(), await CardAsync(), await CardAsync());
        await RateAsync(again, 1, "again", first);
        await RateAsync(again, 2, "again", first);
        await RateAsync(again, 3, "good", second);
        await RateAsync(easy, 1, "easy", second);
        await RateAsync(elsewhere, 1, "good", other);
        await RateAsync(alone, 1, "good", null);

        Assert.Equal(1, await LearnedAsync(_alice, first));
        Assert.Equal(2, await LearnedAsync(_alice, first, second));
        Assert.Equal(0, await LearnedAsync(_alice, Guid.NewGuid()));
    }

    [Fact]
    public async Task ForeignSession_CountsNothing()
    {
        var session = Guid.NewGuid();
        await RateAsync(await CardAsync(), 1, "good", session);

        Assert.Equal(0, await LearnedAsync($"bob-{Guid.NewGuid():N}", session));
        Assert.Equal(1, await LearnedAsync(_alice, session));
    }

    // #1368: Planning compares the number with what LearningEngine has
    [Fact]
    public async Task Reviews_CountEveryRating_AndNameTheLast()
    {
        var session = Guid.NewGuid();
        var (first, second) = (await CardAsync(), await CardAsync());
        await RateAsync(first, 1, "again", session);
        await RateAsync(first, 2, "again", session);
        await RateAsync(second, 1, "good", session);
        await RateAsync(second, 1, "good", session);
        await RateAsync(first, 3, "good", null);

        var learned = await BodyAsync(_alice, session);

        Assert.Equal((2, 3), (learned.Cards, learned.Reviews));
        var last = Stored(db => db.Answers.IgnoreQueryFilters().Where(answer => answer.SessionId == session).Max(answer => answer.AnsweredAt));
        Assert.Equal(last, learned.LastReviewedAt);
    }

    // The user's own cards outlive the topic, LearningEngine has dropped their ratings
    [Fact]
    public async Task DeletedTopic_TakesItsReviewsOut_AlsoWhenTheCardMovesOn()
    {
        var session = Guid.NewGuid();
        var (kept, left) = (await service.AddCardAsync(_alice), await service.AddCardAsync(_alice));
        foreach (var card in new[] { kept, left })
        {
            await service.AddKnownTopicAsync(_alice, card.TopicId);
            await RateAsync(card.Id, 1, "good", session);
        }

        await WriteAsync(db =>
        {
            db.KnownTopics.Remove(db.KnownTopics.IgnoreQueryFilters().Single(topic => topic.TopicId == left.TopicId));
            db.DeletedTopics.Add(DeletedTopic.Of(_alice, left.TopicId, DateTime.UtcNow, deleteOwnCards: false));
        });
        var alone = await BodyAsync(_alice, session);
        await WriteAsync(db => db.Cards.IgnoreQueryFilters().Where(card => card.Id == left.Id)
            .ExecuteUpdate(card => card.SetProperty(entry => entry.TopicId, kept.TopicId)));
        var moved = await BodyAsync(_alice, session);

        Assert.Equal((2, 1), (alone.Cards, alone.Reviews));
        Assert.Equal((2, 1), (moved.Cards, moved.Reviews));
    }

    // Without a topic a card can't be rated, nothing is sent that Flashcards wouldn't count
    [Fact]
    public async Task CardWithoutTopic_TakesNoRating()
    {
        var session = Guid.NewGuid();
        var card = await service.AddCardAsync(_alice);

        using var client = Client(_alice);
        using var response = await client.PostAsJsonAsync(
            $"/cards/{card.Id}/reviews", new { number = 1, rating = "good", responseTimeMs = 0, sessionId = session }, Cancel);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal((0, 0), ((await BodyAsync(_alice, session)).Cards, (await BodyAsync(_alice, session)).Reviews));
    }

    // LearningEngine keeps the record of a flagged card
    [Fact]
    public async Task FlaggedCard_StillCounts()
    {
        var session = Guid.NewGuid();
        var card = await CardAsync();
        await RateAsync(card, 1, "good", session);

        using var client = Client(_alice);
        using var flagged = await client.PostAsync($"/cards/{card}/flag", null, Cancel);

        Assert.Equal(HttpStatusCode.NoContent, flagged.StatusCode);
        Assert.Equal(1, (await BodyAsync(_alice, session)).Reviews);
    }

    // LearningEngine keeps the records from before the reset too
    [Fact]
    public async Task ResetCard_StillCounts()
    {
        var session = Guid.NewGuid();
        var card = await CardAsync();
        await RateAsync(card, 1, "good", session);

        using var client = Client(_alice);
        using var changed = await client.PutAsJsonAsync($"/cards/{card}", new { front = "Neue Frage", back = "Antwort" }, Cancel);

        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        Assert.Null(Stored(db => db.Cards.IgnoreQueryFilters().Single(entry => entry.Id == card)).DueOn);
        Assert.Equal(1, (await BodyAsync(_alice, session)).Reviews);
    }

    // Deleted cards and ratings past their retention only lower the number, nobody waits for them
    [Fact]
    public async Task RatingsGone_AreNoLongerExpected()
    {
        var session = Guid.NewGuid();
        var (deleted, old) = (await CardAsync(), await CardAsync());
        await RateAsync(deleted, 1, "good", session);
        await RateAsync(old, 1, "good", session);

        using var client = Client(_alice);
        using var response = await client.DeleteAsync($"/cards/{deleted}", Cancel);
        response.EnsureSuccessStatusCode();
        var afterDeletion = await BodyAsync(_alice, session);
        await WriteAsync(db => db.Answers.IgnoreQueryFilters().Where(answer => answer.CardId == old).ExecuteDelete());

        Assert.Equal((1, 1), (afterDeletion.Cards, afterDeletion.Reviews));
        Assert.Equal(new LearnedBody(0, 0, null), await BodyAsync(_alice, session));
    }

    [Theory]
    [InlineData("")]
    [InlineData("?sessionId=")]
    [InlineData("?sessionId=heute")]
    [InlineData("?sessionId=00000000-0000-0000-0000-000000000000")]
    public async Task MissingOrBrokenSession_IsRejected(string query)
    {
        using var client = Client(_alice);
        using var response = await client.GetAsync($"/cards/learned{query}", Cancel);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task TwentySessions_AreTheMost()
    {
        using var client = Client(_alice);
        using var most = await client.GetAsync($"/cards/learned?{Query(DailyCards.MaxSessions)}", Cancel);
        using var tooMany = await client.GetAsync($"/cards/learned?{Query(DailyCards.MaxSessions + 1)}", Cancel);

        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.BadRequest), (most.StatusCode, tooMany.StatusCode));

        static string Query(int count) => string.Join('&', Enumerable.Range(0, count).Select(_ => $"sessionId={Guid.NewGuid()}"));
    }

    // Planning asks this itself, a question back would go in circles.
    [Fact]
    public async Task Planning_IsNeverAskedBack()
    {
        await LearnedAsync(_alice, Guid.NewGuid());

        Assert.DoesNotContain(service.Planning.Requests, request => request.User == _alice);
    }

    private async Task<Guid> CardAsync()
    {
        var card = await service.AddCardAsync(_alice);
        await service.AddKnownTopicAsync(_alice, card.TopicId);
        return card.Id;
    }

    private async Task RateAsync(Guid card, int number, string rating, Guid? sessionId)
    {
        using var client = Client(_alice);
        using var response = await client.PostAsJsonAsync($"/cards/{card}/reviews", new { number, rating, responseTimeMs = 0, sessionId }, Cancel);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private async Task<int> LearnedAsync(string user, params Guid[] sessions) => (await BodyAsync(user, sessions)).Cards;

    private async Task<LearnedBody> BodyAsync(string user, params Guid[] sessions)
    {
        using var client = Client(user);
        var query = string.Join('&', sessions.Select(session => $"sessionId={session}"));
        return (await client.GetFromJsonAsync<LearnedBody>($"/cards/learned?{query}", Cancel))!;
    }

    private T Stored<T>(Func<FlashcardsDbContext, T> read)
    {
        using var scope = service.Services.CreateScope();
        return read(scope.ServiceProvider.GetRequiredService<FlashcardsDbContext>());
    }

    private async Task WriteAsync(Action<FlashcardsDbContext> change)
    {
        using var scope = service.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FlashcardsDbContext>();
        change(db);
        await db.SaveChangesAsync(Cancel);
    }

    private HttpClient Client(string user)
    {
        var client = service.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Create(user));
        return client;
    }

    private sealed record LearnedBody(int Cards, int Reviews, DateTime? LastReviewedAt);
}