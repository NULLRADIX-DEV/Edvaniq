using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

using Edvaniq.Services.Flashcards.Application;
using Edvaniq.Services.Flashcards.Domain;
using Edvaniq.Services.Flashcards.Infrastructure;
using Edvaniq.Testing;

using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Services.Flashcards.IntegrationTests;

// What Content's worker may know about a topic's cards before it generates new ones.
public sealed class CardFrontTests(ServiceFactory service) : IClassFixture<ServiceFactory>
{
    private readonly string _alice = $"alice-{Guid.NewGuid():N}";
    private readonly Guid _topic = Guid.NewGuid();

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    // The fronts end up at the AI provider, so nothing the user wrote may leave.
    [Fact]
    public async Task Fronts_LeaveOutEverythingTheUserWroteOrEdited()
    {
        var edited = Generated("Vorher", 1);
        edited.ChangeText("Mein Geheimnis?", "Rückseite");
        var editedMistake = Mistake("Falsch beantwortet, dann geändert?", 2);
        editedMistake.ChangeExplanation("Meine eigene Erklärung");
        await StoreAsync(
            Card.Create(Guid.NewGuid(), _alice, _topic, "Selbst geschrieben?", "Ja", Seed.Now.AddMinutes(3)),
            edited, editedMistake, Generated("Was ist Osmose?", 4), Mistake("Wo läuft die Fotosynthese ab?", 5));

        Assert.Equal(["Wo läuft die Fotosynthese ab?", "Was ist Osmose?"], await FrontsAsync(_topic));
    }

    [Fact]
    public async Task Fronts_HoldPausedAndFlaggedCards()
    {
        var paused = Generated("Pausiert?", 1);
        paused.SetSuspended(true);
        var flagged = Generated("Gemeldet?", 2);
        flagged.Flag(Seed.Now);
        await StoreAsync(paused, flagged);

        Assert.Equal(["Gemeldet?", "Pausiert?"], await FrontsAsync(_topic));
    }

    [Fact]
    public async Task Fronts_AreOnlyOfThisTopic_AndEmptyForAnUnknownOne()
    {
        await StoreAsync(Generated("Hier?", 1), Card.CreateGenerated(Guid.NewGuid(), _alice, Guid.NewGuid(), "Woanders?", "Ja", Source(), Seed.Now));

        Assert.Equal(["Hier?"], await FrontsAsync(_topic));
        Assert.Empty(await FrontsAsync(Guid.NewGuid()));
    }

    [Fact]
    public async Task Fronts_StopAtTheNewestOnes()
    {
        await StoreAsync([.. Enumerable.Range(0, ICardFronts.MaxFronts + 5).Select(i => Generated($"Frage {i}?", i))]);

        var fronts = await FrontsAsync(_topic);

        Assert.Equal(ICardFronts.MaxFronts, fronts.Count);
        Assert.Equal($"Frage {ICardFronts.MaxFronts + 4}?", fronts[0]);
    }

    [Fact]
    public async Task OnlyContentsOwnTokenGetsIn()
    {
        await StoreAsync(Generated("Hier?", 1));
        var path = $"/internal/topics/{_topic}/card-fronts";

        Assert.Equal(HttpStatusCode.OK, await StatusAsync(TestTokens.CreateForClient("content"), path));
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(TestTokens.Create(_alice), path));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(TestTokens.CreateForClient("knowledge"), path));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(TestTokens.Create(_alice, audience: TestTokens.InternalAudience), path));
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(null, path));
    }

    private Card Generated(string front, int minute) =>
        Card.CreateGenerated(Guid.NewGuid(), _alice, _topic, front, "Rückseite", Source(), Seed.Now.AddMinutes(minute));

    private Card Mistake(string front, int minute) =>
        Card.CreateMistake(_alice, _topic, Guid.NewGuid(), front, "Rückseite", "Darum", Source(), Seed.Now.AddMinutes(minute));

    private static CardSource Source() => new(Guid.NewGuid(), Guid.NewGuid(), "simulated", "questions-9");

    private async Task StoreAsync(params Card[] cards)
    {
        using var scope = service.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FlashcardsDbContext>();
        db.Cards.AddRange(cards);
        await db.SaveChangesAsync(Cancel);
    }

    private async Task<IReadOnlyList<string>> FrontsAsync(Guid topicId)
    {
        using var client = ClientWith(TestTokens.CreateForClient("content"));
        var body = await client.GetFromJsonAsync<JsonElement>($"/internal/topics/{topicId}/card-fronts", Cancel);
        return [.. body.GetProperty("fronts").EnumerateArray().Select(front => front.GetString()!)];
    }

    private async Task<HttpStatusCode> StatusAsync(string? token, string path)
    {
        using var client = ClientWith(token);
        using var response = await client.GetAsync(path, Cancel);
        return response.StatusCode;
    }

    private HttpClient ClientWith(string? token)
    {
        var client = service.CreateClient();
        client.DefaultRequestHeaders.Authorization = token is null ? null : new AuthenticationHeaderValue("Bearer", token);
        return client;
    }
}