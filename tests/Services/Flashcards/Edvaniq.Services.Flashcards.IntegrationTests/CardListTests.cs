using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

using Edvaniq.Services.Flashcards.Domain;
using Edvaniq.Services.Flashcards.Infrastructure;
using Edvaniq.Testing;

using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Services.Flashcards.IntegrationTests;

// #434: a user's cards topic by topic, page by page.
public sealed class CardListTests(ServiceFactory service) : IClassFixture<ServiceFactory>
{
    private readonly string _alice = $"alice-{Guid.NewGuid():N}";
    private readonly Guid _topic = Guid.NewGuid();

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    // 60 of them share a moment, the first page ends in the middle of those.
    [Fact]
    public async Task Paging_ShowsEveryCardOnce_EvenWithTheSameCreatedAt()
    {
        var moment = Seed.Now.AddTicks(1234560);
        var older = Enumerable.Range(1, 20).Select(i => Own(_topic, moment.AddMicroseconds(-i))).ToList();
        var same = Enumerable.Range(0, 60).Select(_ => Own(_topic, moment)).ToList();
        var newer = Enumerable.Range(1, 30).Select(i => Own(_topic, moment.AddMicroseconds(i))).ToList();
        await StoreAsync([.. newer, .. same, .. older]);

        var pages = await PagesAsync(_topic);

        Assert.Equal([50, 50, 10], pages.Select(page => page.Count));
        var ids = pages.SelectMany(page => page).Select(IdOf).ToList();
        Assert.Equal(older.AsEnumerable().Reverse().Select(card => card.Id), ids.Take(20));
        Assert.Equal(same.Select(card => card.Id).Order(), ids.Skip(20).Take(60).Order());
        Assert.Equal(newer.Select(card => card.Id), ids.Skip(80));
    }

    [Fact]
    public async Task ExactlyOnePage_HasNoNextOne()
    {
        await StoreAsync([.. Enumerable.Range(0, 50).Select(_ => Own(_topic, Seed.Now))]);

        Assert.Equal([50], (await PagesAsync(_topic)).Select(page => page.Count));
    }

    [Fact]
    public async Task List_HoldsSuspendedCards_ButNoFlaggedOnes_AndOnlyThisTopic()
    {
        var plain = Own(_topic, Seed.Now);
        var suspended = Own(_topic, Seed.Now.AddMinutes(1));
        suspended.SetSuspended(true);
        var flagged = Own(_topic, Seed.Now);
        flagged.Flag(Seed.Now);
        await StoreAsync(plain, suspended, flagged, Own(Guid.NewGuid(), Seed.Now));

        var cards = Assert.Single(await PagesAsync(_topic));

        Assert.Equal([(plain.Id, false), (suspended.Id, true)], cards.Select(card => (IdOf(card), card.GetProperty("suspended").GetBoolean())));
    }

    [Fact]
    public async Task Origin_IsNamed_AndFiltersTheList()
    {
        var own = Own(_topic, Seed.Now);
        var generated = Generated(_topic);
        generated.ChangeText("Neue Frage", "Neue Antwort");
        var mistake = Mistake(_topic);
        await StoreAsync(own, generated, mistake);

        var all = Assert.Single(await PagesAsync(_topic)).ToDictionary(
            IdOf, card => (card.GetProperty("origin").GetString(), card.GetProperty("textChanged").GetBoolean(), card.GetProperty("aiGenerated").GetBoolean()));

        Assert.Equal(
            new() { [own.Id] = ("own", false, false), [generated.Id] = ("generated", true, true), [mistake.Id] = ("mistake", false, true) }, all);
        Assert.Equal([mistake.Id], Assert.Single(await PagesAsync(_topic, "&origin=mistake")).Select(IdOf));
        Assert.Equal([own.Id], Assert.Single(await PagesAsync(_topic, "&origin=own")).Select(IdOf));
        Assert.Equal([generated.Id], Assert.Single(await PagesAsync(_topic, "&origin=generated")).Select(IdOf));
    }

    [Fact]
    public async Task Counts_MatchTheList_ForEveryTopic()
    {
        var (hidden, onlyFlagged) = (Guid.NewGuid(), Guid.NewGuid());
        await WriteAsync(db => db.KnownTopics.Add(KnownTopic.Create(_alice, hidden, Guid.NewGuid(), hidden: true, Seed.Now)));
        var suspended = Mistake(_topic);
        suspended.SetSuspended(true);
        var flagged = Mistake(_topic);
        flagged.Flag(Seed.Now);
        var alone = Own(onlyFlagged, Seed.Now);
        alone.Flag(Seed.Now);
        await StoreAsync(Own(_topic, Seed.Now), Generated(_topic), Mistake(_topic), suspended, flagged, Own(hidden, Seed.Now), alone);
        using var client = ClientFor(_alice);

        var counts = (await client.GetFromJsonAsync<JsonElement>("/cards/counts", Cancel)).GetProperty("topics").EnumerateArray()
            .ToDictionary(
                topic => topic.GetProperty("topicId").GetGuid(),
                topic => (topic.GetProperty("cards").GetInt32(), topic.GetProperty("suspended").GetInt32(), topic.GetProperty("mistakes").GetInt32()));

        Assert.Equal(new() { [_topic] = (4, 1, 2), [hidden] = (1, 0, 0) }, counts);
        foreach (var (topic, count) in counts)
        {
            var cards = (await PagesAsync(topic)).SelectMany(page => page).ToList();
            Assert.Equal(count, (
                cards.Count,
                cards.Count(card => card.GetProperty("suspended").GetBoolean()),
                cards.Count(card => card.GetProperty("origin").GetString() == "mistake")));
        }
    }

    [Fact]
    public async Task ForeignTopic_LooksLikeAnUnknownOne()
    {
        await StoreAsync([.. Enumerable.Range(0, 51).Select(_ => Own(_topic, Seed.Now))]);
        using var alice = ClientFor(_alice);
        using var bob = ClientFor($"bob-{Guid.NewGuid():N}");
        var cursor = (await alice.GetFromJsonAsync<JsonElement>($"/cards?topicId={_topic}", Cancel)).GetProperty("nextCursor").GetString();

        var unknown = await bob.GetStringAsync($"/cards?topicId={Guid.NewGuid()}", Cancel);

        Assert.Equal("""{"cards":[],"nextCursor":null}""", unknown);
        Assert.Equal(unknown, await bob.GetStringAsync($"/cards?topicId={_topic}", Cancel));
        Assert.Equal(unknown, await bob.GetStringAsync($"/cards?topicId={_topic}&cursor={cursor}", Cancel));
        Assert.Equal("""{"topics":[]}""", await bob.GetStringAsync("/cards/counts", Cancel));
    }

    [Theory]
    [InlineData("", "topicId", "Es fehlt das Thema der Karten.")]
    [InlineData("?topicId=00000000-0000-0000-0000-000000000000", "topicId", "Es fehlt das Thema der Karten.")]
    [InlineData("?topicId=6f0c1d0e-6f43-4d0a-9d0f-0a4f6f1c2b3a&origin=Mistake", "origin", "Diese Art von Karten gibt es nicht.")]
    [InlineData("?topicId=6f0c1d0e-6f43-4d0a-9d0f-0a4f6f1c2b3a&cursor=abc", "cursor", "Hier geht die Liste nicht weiter. Lade sie neu.")]
    public async Task BrokenQuery_IsTurnedAway(string query, string field, string message)
    {
        using var client = ClientFor(_alice);

        using var response = await client.GetAsync($"/cards{query}", Cancel);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var errors = (await response.Content.ReadFromJsonAsync<JsonElement>(Cancel)).GetProperty("errors");
        Assert.Equal(message, errors.GetProperty(field)[0].GetString());
    }

    private Card Own(Guid topic, DateTime createdAt) => Card.Create(Guid.NewGuid(), _alice, topic, "Frage", "Antwort", createdAt);

    private Card Generated(Guid topic) => Card.CreateGenerated(Guid.NewGuid(), _alice, topic, "Frage", "Antwort", Source(), Seed.Now);

    private Card Mistake(Guid topic) => Card.CreateMistake(_alice, topic, Guid.NewGuid(), "Frage", "Antwort", null, Source(), Seed.Now);

    private static CardSource Source() => new(Guid.NewGuid(), Guid.NewGuid(), "simulated", "questions-9");

    private static Guid IdOf(JsonElement card) => card.GetProperty("id").GetGuid();

    // Follows the cursor to the end, like the list in the app.
    private async Task<List<List<JsonElement>>> PagesAsync(Guid topic, string filter = "")
    {
        using var client = ClientFor(_alice);
        var pages = new List<List<JsonElement>>();
        string? cursor = null;
        do
        {
            var next = cursor is null ? "" : $"&cursor={cursor}";
            var page = await client.GetFromJsonAsync<JsonElement>($"/cards?topicId={topic}{filter}{next}", Cancel);
            pages.Add([.. page.GetProperty("cards").EnumerateArray()]);
            cursor = page.GetProperty("nextCursor").GetString();
        }
        while (cursor is not null && pages.Count < 10);

        return pages;
    }

    private Task StoreAsync(params Card[] cards) => WriteAsync(db => db.Cards.AddRange(cards));

    private async Task WriteAsync(Action<FlashcardsDbContext> write)
    {
        using var scope = service.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FlashcardsDbContext>();
        write(db);
        await db.SaveChangesAsync(Cancel);
    }

    private HttpClient ClientFor(string user)
    {
        var client = service.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Create(user));
        return client;
    }
}