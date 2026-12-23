using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

using Edvaniq.BuildingBlocks.Application;
using Edvaniq.BuildingBlocks.Messaging;
using Edvaniq.Services.Flashcards.Contracts;
using Edvaniq.Services.Flashcards.Domain;
using Edvaniq.Services.Flashcards.Infrastructure;
using Edvaniq.Testing;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Services.Flashcards.IntegrationTests;

// #473: a flag pauses the user's card at once and sends ItemFlagged once.
public sealed class FlagTests(ServiceFactory service) : IClassFixture<ServiceFactory>
{
    private static readonly string Subject = EventRoute.For(typeof(ItemFlagged)).Subject;

    [Fact]
    public async Task Flag_PausesTheCard_AndSendsItemFlagged()
    {
        var alice = NewUser("alice");
        var card = await AddCardAsync(alice);
        var other = await AddCardAsync(alice);
        Assert.Equal(new[] { card.Id, other.Id }.Order(), Learnable(alice).Order());

        Assert.Equal(HttpStatusCode.NoContent, await FlagAsync(alice, card.Id));

        Assert.Equal([other.Id], Learnable(alice));
        Assert.Equal(HttpStatusCode.NotFound, await GetAsync(alice, card.Id));
        Assert.Equal(HttpStatusCode.OK, await GetAsync(alice, other.Id));
        var flaggedAt = Stored(card.Id).FlaggedAt;
        Assert.NotNull(flaggedAt);
        Assert.Equal(new ItemFlagged(alice, card.Id, card.TopicId, flaggedAt.Value), Assert.Single(Sent(card.Id)));
        Assert.Empty(Sent(other.Id));
    }

    [Fact]
    public async Task SecondFlag_ChangesNothing_AndSendsNothing()
    {
        var alice = NewUser("alice");
        var card = await AddCardAsync(alice);
        Assert.Equal(HttpStatusCode.NoContent, await FlagAsync(alice, card.Id));
        var first = Stored(card.Id).FlaggedAt;

        Assert.Equal(HttpStatusCode.NoContent, await FlagAsync(alice, card.Id));

        Assert.Equal(first, Stored(card.Id).FlaggedAt);
        Assert.Single(Sent(card.Id));
    }

    // #477: the reason is optional and stays here, the event has no field for it.
    [Theory]
    [InlineData("{\"reason\":\"wrong\"}", ReportReason.Wrong)]
    [InlineData("{\"reason\":\"inappropriate\"}", ReportReason.Inappropriate)]
    [InlineData("{\"reason\":null}", null)]
    [InlineData("{}", null)]
    public async Task Reason_IsStored_AndASecondFlagKeepsIt(string body, ReportReason? expected)
    {
        var alice = NewUser("alice");
        var card = await AddCardAsync(alice);

        Assert.Equal(HttpStatusCode.NoContent, await FlagAsync(alice, card.Id, body));
        Assert.Equal(HttpStatusCode.NoContent, await FlagAsync(alice, card.Id, "{\"reason\":\"wrong\"}"));

        Assert.Equal(expected, Stored(card.Id).ReportReason);
        Assert.Single(Sent(card.Id));
    }

    [Theory]
    [InlineData("spam")]
    [InlineData("0")]
    [InlineData("Wrong")]
    [InlineData("")]
    public async Task UnknownReason_IsInvalid_AndFlagsNothing(string reason)
    {
        var alice = NewUser("alice");
        var card = await AddCardAsync(alice);

        Assert.Equal(HttpStatusCode.BadRequest, await FlagAsync(alice, card.Id, JsonSerializer.Serialize(new { reason })));

        Assert.Null(Stored(card.Id).FlaggedAt);
        Assert.Empty(Sent(card.Id));
    }

    // Both show the same content, each has records of its own in LearningEngine.
    [Fact]
    public async Task OneDirection_PausesBoth_AndSendsOneEventEach()
    {
        var alice = NewUser("alice");
        var pair = await AddPairAsync(alice);
        var otherPair = await AddPairAsync(alice);

        Assert.Equal(HttpStatusCode.NoContent, await FlagAsync(alice, pair[1].Id));
        Assert.Equal(HttpStatusCode.NoContent, await FlagAsync(alice, pair[0].Id));

        Assert.Equal(otherPair.Select(card => card.Id).Order(), Learnable(alice).Order());
        Assert.All(pair, card => Assert.Single(Sent(card.Id)));
        Assert.All(otherPair, card => Assert.Empty(Sent(card.Id)));
    }

    [Fact]
    public async Task FlagsAtOnce_OnBothDirections_SendOneEventEach()
    {
        var alice = NewUser("alice");
        var pair = await AddPairAsync(alice);

        var statuses = await Task.WhenAll(Enumerable.Range(0, 6).Select(i => FlagAsync(alice, pair[i % 2].Id)));

        Assert.All(statuses, status => Assert.Equal(HttpStatusCode.NoContent, status));
        Assert.Empty(Learnable(alice));
        Assert.All(pair, card => Assert.Single(Sent(card.Id)));
    }

    [Fact]
    public async Task SomeoneElsesCard_LooksLikeNone_AndStaysUnflagged()
    {
        var alice = NewUser("alice");
        var card = await AddCardAsync(alice);

        Assert.Equal(HttpStatusCode.NotFound, await FlagAsync(NewUser("bob"), card.Id));
        Assert.Equal(HttpStatusCode.NotFound, await FlagAsync(alice, Guid.NewGuid()));

        Assert.Equal([card.Id], Learnable(alice));
        Assert.Empty(Sent(card.Id));
    }

    private static string NewUser(string name) => $"{name}-{Guid.NewGuid():N}";

    private async Task<Card> AddCardAsync(string owner)
    {
        var card = await service.AddCardAsync(owner);
        await service.AddKnownTopicAsync(owner, card.TopicId);
        return card;
    }

    private async Task<IReadOnlyList<Card>> AddPairAsync(string owner)
    {
        var pair = await service.AddPairAsync(owner);
        await service.AddKnownTopicAsync(owner, pair[0].TopicId);
        return pair;
    }

    private async Task<HttpStatusCode> FlagAsync(string user, Guid cardId, string? body = null)
    {
        using var client = ClientFor(user);
        using var content = body is null ? null : new StringContent(body, Encoding.UTF8, "application/json");
        using var response = await client.PostAsync($"/cards/{cardId}/flag", content, TestContext.Current.CancellationToken);
        return response.StatusCode;
    }

    private async Task<HttpStatusCode> GetAsync(string user, Guid cardId)
    {
        using var client = ClientFor(user);
        using var response = await client.GetAsync($"/cards/{cardId}", TestContext.Current.CancellationToken);
        return response.StatusCode;
    }

    // The query every learning view builds on, as the user would run it.
    private List<Guid> Learnable(string user)
    {
        using var scope = service.Services.CreateScope();
        using var db = new FlashcardsDbContext(
            scope.ServiceProvider.GetRequiredService<DbContextOptions<FlashcardsDbContext>>(), new FixedUser(user));
        return [.. db.LearnableCards.Select(card => card.Id)];
    }

    private Card Stored(Guid cardId) =>
        Query(db => db.Cards.IgnoreQueryFilters().AsNoTracking().Single(card => card.Id == cardId));

    private List<ItemFlagged> Sent(Guid cardId) =>
        Query(db => db.Set<OutboxMessage>().AsNoTracking().Where(message => message.Subject == Subject).Select(message => message.Payload).ToList())
            .Select(payload => JsonSerializer.Deserialize<ItemFlagged>(payload, JsonSerializerOptions.Web)!)
            .Where(flagged => flagged.ItemId == cardId)
            .ToList();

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

    private sealed class FixedUser(string id) : ICurrentUser
    {
        public string Id => id;
    }
}