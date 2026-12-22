using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

using Edvaniq.BuildingBlocks.Messaging;
using Edvaniq.Services.Flashcards.Application;
using Edvaniq.Services.Flashcards.Domain;
using Edvaniq.Services.Flashcards.Infrastructure;
using Edvaniq.Services.Knowledge.Contracts;
using Edvaniq.Testing;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Services.Flashcards.IntegrationTests;

// POST /cards, with Knowledge behind the real client.
public sealed class NewCardTests(ServiceFactory service) : IClassFixture<ServiceFactory>
{
    [Fact]
    public async Task Card_IsStoredAtTheTopic_AndCanBeReadBack()
    {
        var alice = NewUser("alice");
        var goal = Guid.NewGuid();
        var topic = service.Knowledge.AddTopic(alice, goal);
        using var client = ClientFor(alice);

        using var response = await PostAsync(client, new { topicId = topic, front = "  Was spaltet Licht?\n", back = " Wasser " });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var card = Assert.Single(await CardsAsync(response));
        Assert.Equal((topic, "Was spaltet Licht?", "Wasser", null), (card.TopicId, card.Front, card.Back, card.PairId));
        Assert.Equal($"/cards/{card.Id}", response.Headers.Location?.ToString());
        Assert.Equal(card, await client.GetFromJsonAsync<CardBody>($"/cards/{card.Id}", TestContext.Current.CancellationToken));
        var known = Assert.Single(KnownOf(alice));
        Assert.Equal((topic, goal, false), (known.TopicId, known.LearningGoalId, known.Hidden));
    }

    [Fact]
    public async Task Knowledge_IsAskedWithTheCallersToken_AndNothingElse()
    {
        var alice = NewUser("alice");
        var topic = service.Knowledge.AddTopic(alice);
        using var client = ClientFor(alice);
        client.DefaultRequestHeaders.Add("Cookie", "a=b");

        using var response = await PostAsync(client, new { topicId = topic, front = "Frage", back = "Antwort" });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var asked = Assert.Single(service.Knowledge.Requests, request => request.User == alice);
        Assert.Equal((HttpMethod.Get, $"/topics/{topic}"), (asked.Method, asked.Path));
        Assert.DoesNotContain("Cookie", asked.Headers);
    }

    [Fact]
    public async Task BothDirections_MakeTwoCards_ThatBelongTogether()
    {
        var alice = NewUser("alice");
        var topic = service.Knowledge.AddTopic(alice);
        using var client = ClientFor(alice);

        using var response = await PostAsync(client, new { topicId = topic, front = "Hund", back = "dog", bothDirections = true });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var cards = await CardsAsync(response);
        Assert.Equal([("Hund", "dog"), ("dog", "Hund")], cards.Select(card => (card.Front, card.Back)));
        Assert.NotEqual(cards[0].Id, cards[1].Id);
        Assert.NotNull(cards[0].PairId);
        Assert.Equal(cards[0].PairId, cards[1].PairId);
        Assert.Equal(cards.Select(card => card.Id).Order(), StoredOf(alice).Select(card => card.Id).Order());
    }

    [Fact]
    public async Task FullLength_IsStoredWhole()
    {
        var alice = NewUser("alice");
        var topic = service.Knowledge.AddTopic(alice);
        using var client = ClientFor(alice);
        var (front, back) = (new string('ä', Card.FrontMaxLength), new string('ß', Card.BackMaxLength));

        using var response = await PostAsync(client, new { topicId = topic, front, back });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var stored = Assert.Single(StoredOf(alice));
        Assert.Equal((front, back), (stored.Front, stored.Back));
    }

    // CardTextTests has every rule, this shows the hints arrive and nothing is stored or asked.
    [Fact]
    public async Task EmptyCard_IsTurnedAwayWithAHintPerField_AndStoresNothing()
    {
        var alice = NewUser("alice");
        using var client = ClientFor(alice);

        using var response = await PostAsync(client, new { front = " ", back = "" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var errors = (await JsonAsync(response)).GetProperty("errors");
        Assert.Equal("Wähle ein Thema für die Karte.", errors.GetProperty("topicId")[0].GetString());
        Assert.Equal(CardText.FrontMissing, errors.GetProperty("front")[0].GetString());
        Assert.Equal(CardText.BackMissing, errors.GetProperty("back")[0].GetString());
        Assert.Empty(StoredOf(alice));
        Assert.DoesNotContain(service.Knowledge.Requests, request => request.User == alice);
    }

    [Fact]
    public async Task ForeignTopic_IsNotFound_AndStoresNothing()
    {
        var bob = NewUser("bob");
        var topic = service.Knowledge.AddTopic(NewUser("alice"));
        using var client = ClientFor(bob);

        using var response = await PostAsync(client, new { topicId = topic, front = "Frage", back = "Antwort" });

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Empty(StoredOf(bob));
        Assert.Empty(KnownOf(bob));
    }

    [Fact]
    public async Task HiddenTopic_IsAConflict_AndStoresNothing()
    {
        var alice = NewUser("alice");
        var topic = service.Knowledge.AddTopic(alice, hidden: true);
        using var client = ClientFor(alice);

        using var response = await PostAsync(client, new { topicId = topic, front = "Frage", back = "Antwort" });

        await AssertHiddenAsync(response);
        Assert.Empty(StoredOf(alice));
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.Unauthorized)]
    public async Task KnowledgeFailing_GivesAHint_AndStoresNothing(HttpStatusCode status)
    {
        var alice = NewUser("alice");
        var topic = service.Knowledge.AddTopic(alice);
        service.Knowledge.Down(alice, status);
        using var client = ClientFor(alice);

        using var response = await PostAsync(client, new { topicId = topic, front = "Frage", back = "Antwort" });

        await AssertUnavailableAsync(response);
        Assert.Empty(StoredOf(alice));
    }

    // The gateway gives up after 8 s, our answer has to come first.
    [Fact]
    public async Task KnowledgeHanging_AnswersBeforeTheGatewayGivesUp()
    {
        var alice = NewUser("alice");
        var topic = service.Knowledge.AddTopic(alice);
        service.Knowledge.Hang(alice);
        using var client = ClientFor(alice);
        var watch = Stopwatch.StartNew();

        using var response = await PostAsync(client, new { topicId = topic, front = "Frage", back = "Antwort" });

        Assert.InRange(watch.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(8));
        await AssertUnavailableAsync(response);
        Assert.Empty(StoredOf(alice));
    }

    // Knowledge answers with the topic, but an event that removed it was handled first.
    [Fact]
    public async Task TopicRemovedWhileAsking_IsNotFound()
    {
        var alice = NewUser("alice");
        var goal = Guid.NewGuid();
        var topic = service.Knowledge.AddTopic(alice, goal);
        service.Knowledge.Meanwhile(topic, () => HandleAsync(new TopicsChanged(alice, goal, DateTime.UtcNow, [], [])));
        using var client = ClientFor(alice);

        using var response = await PostAsync(client, new { topicId = topic, front = "Frage", back = "Antwort" });

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Empty(StoredOf(alice));
        Assert.Empty(KnownOf(alice));
    }

    [Fact]
    public async Task TopicHiddenWhileAsking_StaysHidden()
    {
        var alice = NewUser("alice");
        var goal = Guid.NewGuid();
        var topic = service.Knowledge.AddTopic(alice, goal);
        service.Knowledge.Meanwhile(topic, () => HandleAsync(new TopicsChanged(alice, goal, DateTime.UtcNow, [], [topic])));
        using var client = ClientFor(alice);

        using var response = await PostAsync(client, new { topicId = topic, front = "Frage", back = "Antwort" });

        await AssertHiddenAsync(response);
        Assert.True(Assert.Single(KnownOf(alice)).Hidden);
        Assert.Empty(StoredOf(alice));
    }

    // The state is from before the topic, so it knows neither the topic nor its card.
    [Fact]
    public async Task OlderState_AfterTheCard_KeepsTheTopicAsKnowledgeNamedIt()
    {
        var alice = NewUser("alice");
        var goal = Guid.NewGuid();
        var topic = service.Knowledge.AddTopic(alice, goal);
        using var client = ClientFor(alice);
        using var response = await PostAsync(client, new { topicId = topic, front = "Frage", back = "Antwort" });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var before = Assert.Single(KnownOf(alice));

        await HandleAsync(new TopicsChanged(alice, goal, before.AsOf.AddSeconds(-2), [], []));
        await HandleAsync(new TopicsChanged(alice, goal, before.AsOf.AddSeconds(-1), [], [topic]));

        var after = Assert.Single(KnownOf(alice));
        Assert.Equal((topic, false, before.AsOf), (after.TopicId, after.Hidden, after.AsOf));
    }

    [Fact]
    public async Task TopicGone_KeepsTheUsersOwnCard()
    {
        var alice = NewUser("alice");
        var goal = Guid.NewGuid();
        var topic = service.Knowledge.AddTopic(alice, goal);
        using var client = ClientFor(alice);
        using var response = await PostAsync(client, new { topicId = topic, front = "Frage", back = "Antwort" });
        var card = Assert.Single(await CardsAsync(response));

        await HandleAsync(new TopicsChanged(alice, goal, DateTime.UtcNow.AddSeconds(1), [], []));

        Assert.Empty(KnownOf(alice));
        Assert.Equal(card, await client.GetFromJsonAsync<CardBody>($"/cards/{card.Id}", TestContext.Current.CancellationToken));
    }

    // All want to store the same topic first.
    [Fact]
    public async Task CardsAtTheSameTime_AreAllStored()
    {
        var alice = NewUser("alice");
        var topic = service.Knowledge.AddTopic(alice);
        using var client = ClientFor(alice);

        var responses = await Task.WhenAll(Enumerable.Range(1, 3)
            .Select(number => PostAsync(client, new { topicId = topic, front = $"Frage {number}", back = "Antwort" })));

        Assert.All(responses, response => Assert.Equal(HttpStatusCode.Created, response.StatusCode));
        Assert.Equal(3, StoredOf(alice).Count);
        Assert.Single(KnownOf(alice));
    }

    [Fact]
    public async Task CardText_IsInNoLogAndNoEvent()
    {
        var alice = NewUser("alice");
        var topic = service.Knowledge.AddTopic(alice);
        var (front, back) = ($"Frage {Guid.NewGuid():N}", $"Antwort {Guid.NewGuid():N}");
        using var client = ClientFor(alice);

        using var stored = await PostAsync(client, new { topicId = topic, front, back });
        using var refused = await PostAsync(client, new { topicId = Guid.NewGuid(), front, back });

        Assert.Equal(HttpStatusCode.Created, stored.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, refused.StatusCode);
        Assert.Empty(service.Logs.Containing(front));
        Assert.Empty(service.Logs.Containing(back));
        Assert.Empty(Query(db => db.Set<OutboxMessage>().ToList()));
    }

    private static string NewUser(string name) => $"{name}-{Guid.NewGuid():N}";

    private static Task<HttpResponseMessage> PostAsync(HttpClient client, object body) =>
        client.PostAsJsonAsync("/cards", body, TestContext.Current.CancellationToken);

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response) =>
        await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);

    private static async Task<IReadOnlyList<CardBody>> CardsAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<CardsBody>(TestContext.Current.CancellationToken))!.Cards;

    private static async Task AssertHiddenAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var problem = await JsonAsync(response);
        Assert.Equal("topicHidden", problem.GetProperty("code").GetString());
        Assert.Equal("Das Thema ist ausgeblendet. Blende es zuerst ein.", problem.GetProperty("detail").GetString());
    }

    private static async Task AssertUnavailableAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("Die Themen sind gerade nicht erreichbar. Versuch es gleich noch einmal.", (await JsonAsync(response)).GetProperty("title").GetString());
    }

    // The handler and its save, without the broker in between.
    private async Task HandleAsync(TopicsChanged changed)
    {
        using var scope = service.Services.CreateScope();
        await ActivatorUtilities.CreateInstance<TopicsChangedHandler>(scope.ServiceProvider)
            .HandleAsync(changed, TestContext.Current.CancellationToken);
        await scope.ServiceProvider.GetRequiredService<FlashcardsDbContext>().SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private List<Card> StoredOf(string user) => Query(db => db.Cards.IgnoreQueryFilters().Where(card => card.OwnerId == user).ToList());

    private List<KnownTopic> KnownOf(string user) => Query(db => db.KnownTopics.IgnoreQueryFilters().Where(topic => topic.OwnerId == user).ToList());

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

    private sealed record CardsBody(IReadOnlyList<CardBody> Cards);

    private sealed record CardBody(Guid Id, Guid TopicId, string Front, string Back, Guid? PairId);
}