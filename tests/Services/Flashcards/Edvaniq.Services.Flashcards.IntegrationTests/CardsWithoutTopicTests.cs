using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

using Edvaniq.BuildingBlocks.Application;
using Edvaniq.Services.Flashcards.Domain;
using Edvaniq.Services.Flashcards.Infrastructure;
using Edvaniq.SharedKernel;
using Edvaniq.Testing;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Services.Flashcards.IntegrationTests;

// #1216: own cards whose topic is gone, and how many own cards a topic has.
public sealed class CardsWithoutTopicTests(ServiceFactory service) : IClassFixture<ServiceFactory>
{
    private const string Group = "/cards/without-topic";

    private readonly string _alice = $"alice-{Guid.NewGuid():N}";
    private readonly Guid _gone = Guid.NewGuid();

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Group_HoldsOwnCardsOfUnknownTopics_OldestFirst()
    {
        var topic = await KnownAsync(hidden: false);
        var hidden = await KnownAsync(hidden: true);
        var newer = Own(_gone, daysAgo: 1);
        var older = Own(Guid.NewGuid(), daysAgo: 2);
        var suspended = Own(_gone, daysAgo: 0);
        suspended.SetSuspended(true);
        var flagged = Own(_gone);
        flagged.Flag(Seed.Now);
        await StoreAsync(newer, older, suspended, flagged, Generated(_gone), Mistake(_gone), Own(topic), Own(hidden));
        using var client = ClientFor(_alice);

        var group = await client.GetFromJsonAsync<JsonElement>(Group, Cancel);

        Assert.Equal(3, group.GetProperty("count").GetInt32());
        Assert.Equal([older.Id, newer.Id, suspended.Id], IdsOf(group));
    }

    [Fact]
    public async Task LongGroup_IsCutOff_ButCountedInFull()
    {
        await StoreAsync([.. Enumerable.Range(0, 203).Select(_ => Own(_gone))]);
        using var client = ClientFor(_alice);

        var group = await client.GetFromJsonAsync<JsonElement>(Group, Cancel);

        Assert.Equal((203, 200), (group.GetProperty("count").GetInt32(), IdsOf(group).Count));
    }

    [Fact]
    public async Task AllAtOnce_GoToTheTopic_AndAreDueAgainWithTheirHistory()
    {
        var learned = Own(_gone, daysAgo: 30);
        var answer = Answer.Give(learned, CardRating.Good, 1200, null, Seed.Now.AddDays(-30));
        var fresh = Own(Guid.NewGuid());
        var suspended = Own(_gone);
        suspended.SetSuspended(true);
        var generated = Generated(_gone);
        await StoreAsync([learned, fresh, suspended, generated], answer);
        var topic = service.Knowledge.AddTopic(_alice);
        using var client = ClientFor(_alice);
        Assert.Empty(await DueAsync());

        Assert.Equal(3, await AssignedAsync(client, topic));

        Assert.All(new[] { learned, fresh, suspended }, card => Assert.Equal(topic, Stored(card.Id).TopicId));
        Assert.Equal(_gone, Stored(generated.Id).TopicId);
        Assert.Equal(Schedule(learned), Schedule(Stored(learned.Id)));
        Assert.True(Stored(suspended.Id).Suspended);
        Assert.Equal(new[] { learned.Id, fresh.Id }.Order(), (await DueAsync()).Order());
        Assert.Equal(0, (await client.GetFromJsonAsync<JsonElement>(Group, Cancel)).GetProperty("count").GetInt32());

        // A second click finds nothing left.
        Assert.Equal(0, await AssignedAsync(client, topic));
    }

    [Fact]
    public async Task OneCard_LeavesTheGroupOnItsOwn()
    {
        var (moved, left) = (Own(_gone), Own(_gone));
        await StoreAsync(moved, left);
        var topic = service.Knowledge.AddTopic(_alice);
        using var client = ClientFor(_alice);

        using var response = await client.PutAsJsonAsync(
            $"/cards/{moved.Id}", new { front = moved.Front, back = moved.Back, topicId = topic }, Cancel);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal([left.Id], IdsOf(await client.GetFromJsonAsync<JsonElement>(Group, Cancel)));
        Assert.Equal([moved.Id], await DueAsync());
    }

    [Theory]
    [InlineData("foreign", HttpStatusCode.NotFound, "topicNotFound")]
    [InlineData("missing", HttpStatusCode.NotFound, "topicNotFound")]
    [InlineData("hidden", HttpStatusCode.Conflict, "topicHidden")]
    public async Task UnusableTopic_IsRefused_AndChangesNothing(string kind, HttpStatusCode status, string code)
    {
        var card = Own(_gone);
        await StoreAsync(card);
        var topic = kind switch
        {
            "foreign" => service.Knowledge.AddTopic($"bob-{Guid.NewGuid():N}"),
            "hidden" => service.Knowledge.AddTopic(_alice, hidden: true),
            _ => Guid.NewGuid(),
        };
        using var client = ClientFor(_alice);

        using var response = await AssignAsync(client, topic);

        Assert.Equal(status, response.StatusCode);
        Assert.Equal(code, (await response.Content.ReadFromJsonAsync<JsonElement>(Cancel)).GetProperty("code").GetString());
        AssertUnchanged(card);
    }

    // The topic goes after Knowledge looked and before the cards are moved.
    [Fact]
    public async Task TopicDeletedMeanwhile_IsRefused_AndChangesNothing()
    {
        var card = Own(_gone);
        await StoreAsync(card);
        var topic = service.Knowledge.AddTopic(_alice);
        service.Knowledge.Meanwhile(topic, () => WriteAsync(db => db.DeletedTopics.Add(DeletedTopic.Of(_alice, topic, Seed.Now))));
        using var client = ClientFor(_alice);

        using var response = await AssignAsync(client, topic);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        AssertUnchanged(card);
    }

    [Fact]
    public async Task KnowledgeFailing_GivesAHint_AndChangesNothing()
    {
        var card = Own(_gone);
        await StoreAsync(card);
        var topic = service.Knowledge.AddTopic(_alice);
        service.Knowledge.Down(_alice, HttpStatusCode.ServiceUnavailable);
        using var client = ClientFor(_alice);

        using var response = await AssignAsync(client, topic);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        AssertUnchanged(card);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    public async Task WithoutATopic_IsTurnedAway(string? topicId)
    {
        using var client = ClientFor(_alice);

        using var response = await client.PutAsJsonAsync($"{Group}/topic", new { topicId }, Cancel);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var errors = (await response.Content.ReadFromJsonAsync<JsonElement>(Cancel)).GetProperty("errors");
        Assert.Equal("Wähle ein Thema für die Karten.", errors.GetProperty("topicId")[0].GetString());
    }

    [Fact]
    public async Task OwnCounts_NameEachTopic_WithSuspendedAndFlaggedCards_ButNoGeneratedOnes()
    {
        var (first, second, third) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var suspended = Own(first);
        suspended.SetSuspended(true);
        var flagged = Own(first);
        flagged.Flag(Seed.Now);
        await StoreAsync(Own(first), suspended, flagged, Generated(first), Mistake(first), Own(second), Generated(third));
        using var client = ClientFor(_alice);

        var counts = await CountsAsync(client);

        Assert.Equal(new Dictionary<Guid, int> { [first] = 3, [second] = 1 }, counts);
    }

    [Fact]
    public async Task OtherUser_NeitherSeesNorMovesThem()
    {
        var card = Own(_gone);
        await StoreAsync(card);
        var bob = $"bob-{Guid.NewGuid():N}";
        using var client = ClientFor(bob);

        Assert.Equal(0, (await client.GetFromJsonAsync<JsonElement>(Group, Cancel)).GetProperty("count").GetInt32());
        Assert.Empty(await CountsAsync(client));
        Assert.Equal(0, await AssignedAsync(client, service.Knowledge.AddTopic(bob)));
        AssertUnchanged(card);
    }

    private Card Own(Guid topic, int daysAgo = 0) =>
        Card.Create(Guid.NewGuid(), _alice, topic, "Frage", "Antwort", Seed.Now.AddDays(-daysAgo));

    private Card Generated(Guid topic) => Card.CreateGenerated(Guid.NewGuid(), _alice, topic, "Frage", "Antwort", Source(), Seed.Now);

    private Card Mistake(Guid topic) => Card.CreateMistake(_alice, topic, Guid.NewGuid(), "Frage", "Antwort", null, Source(), Seed.Now);

    private static CardSource Source() => new(Guid.NewGuid(), Guid.NewGuid(), "simulated", "questions-9");

    private async Task<Guid> KnownAsync(bool hidden)
    {
        var topic = Guid.NewGuid();
        await WriteAsync(db => db.KnownTopics.Add(KnownTopic.Create(_alice, topic, Guid.NewGuid(), hidden, Seed.Now)));
        return topic;
    }

    private Task StoreAsync(params Card[] cards) => WriteAsync(db => db.Cards.AddRange(cards));

    private Task StoreAsync(Card[] cards, Answer answer) => WriteAsync(db =>
    {
        db.Cards.AddRange(cards);
        db.Answers.Add(answer);
    });

    private async Task WriteAsync(Action<FlashcardsDbContext> write)
    {
        using var scope = service.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FlashcardsDbContext>();
        write(db);
        await db.SaveChangesAsync(Cancel);
    }

    private Card Stored(Guid id)
    {
        using var scope = service.Services.CreateScope();
        return scope.ServiceProvider.GetRequiredService<FlashcardsDbContext>()
            .Cards.IgnoreQueryFilters().AsNoTracking().Single(card => card.Id == id);
    }

    private void AssertUnchanged(Card card)
    {
        var stored = Stored(card.Id);
        Assert.Equal((card.TopicId, card.Version), (stored.TopicId, stored.Version));
    }

    private async Task<List<Guid>> DueAsync()
    {
        using var scope = service.Services.CreateScope();
        await using var db = new FlashcardsDbContext(
            scope.ServiceProvider.GetRequiredService<DbContextOptions<FlashcardsDbContext>>(), new FixedUser(_alice));
        return await db.DueCards(StudyDay.Of(DateTime.UtcNow)).Select(card => card.Id).ToListAsync(Cancel);
    }

    private static Task<HttpResponseMessage> AssignAsync(HttpClient client, Guid topicId) =>
        client.PutAsJsonAsync($"{Group}/topic", new { topicId }, Cancel);

    private static async Task<int> AssignedAsync(HttpClient client, Guid topicId)
    {
        using var response = await AssignAsync(client, topicId);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>(Cancel)).GetProperty("assigned").GetInt32();
    }

    private static async Task<Dictionary<Guid, int>> CountsAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<JsonElement>("/cards/own-counts", Cancel)).GetProperty("topics").EnumerateArray()
            .ToDictionary(topic => topic.GetProperty("topicId").GetGuid(), topic => topic.GetProperty("ownCards").GetInt32());

    private static List<Guid> IdsOf(JsonElement group) =>
        [.. group.GetProperty("cards").EnumerateArray().Select(card => card.GetProperty("id").GetGuid())];

    private static (double?, double?, DateOnly?, DateOnly?, int) Schedule(Card card) =>
        (card.Stability, card.Difficulty, card.LastReviewOn, card.DueOn, card.ReviewCount);

    private HttpClient ClientFor(string user)
    {
        var client = service.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Create(user));
        return client;
    }

    private sealed class FixedUser(string id) : ICurrentUser
    {
        public string Id => id;
    }
}