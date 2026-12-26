using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;

using Edvaniq.Services.Flashcards.Domain;
using Edvaniq.Testing;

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

    private async Task<int> LearnedAsync(string user, params Guid[] sessions)
    {
        using var client = Client(user);
        var query = string.Join('&', sessions.Select(session => $"sessionId={session}"));
        return (await client.GetFromJsonAsync<LearnedBody>($"/cards/learned?{query}", Cancel))!.Cards;
    }

    private HttpClient Client(string user)
    {
        var client = service.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Create(user));
        return client;
    }

    private sealed record LearnedBody(int Cards);
}