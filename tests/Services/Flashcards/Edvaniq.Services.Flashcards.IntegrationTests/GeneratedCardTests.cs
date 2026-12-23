using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

using Edvaniq.BuildingBlocks.Application;
using Edvaniq.BuildingBlocks.Contracts;
using Edvaniq.BuildingBlocks.Messaging;
using Edvaniq.Services.Content.Contracts;
using Edvaniq.Services.Flashcards.Application;
using Edvaniq.Services.Flashcards.Domain;
using Edvaniq.Services.Flashcards.Infrastructure;
using Edvaniq.Services.Knowledge.Contracts;
using Edvaniq.SharedKernel;
using Edvaniq.Testing;

using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Services.Flashcards.IntegrationTests;

// #498: generated cards arrive once and go with their document.
public sealed class GeneratedCardTests(ServiceFactory service) : IClassFixture<ServiceFactory>
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private readonly string _alice = $"alice-{Guid.NewGuid():N}";
    private readonly Guid _topic = Guid.NewGuid();
    private readonly Guid _document = Guid.NewGuid();

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private InMemoryTransport Broker => service.Services.GetRequiredService<InMemoryTransport>();

    [Fact]
    public async Task GeneratedCard_KeepsItsSource_AndTheApiNamesIt()
    {
        var item = Item();

        await DeliverAsync(Generated(item));

        var card = Assert.Single(CardsOf(_alice));
        var source = new CardSource(_document, item.SectionId, item.ModelId, item.PromptVersion);
        Assert.Equal((item.ItemId, _topic, CardOrigin.Generated, source), (card.Id, card.TopicId, card.Origin, card.Source));
        var own = await service.AddCardAsync(_alice);
        Assert.Equal(new SourceDto(_document, item.SectionId, item.ModelId, item.PromptVersion), (await GetAsync(card.Id)).Source);
        Assert.Null((await GetAsync(own.Id)).Source);
    }

    // The inbox drops a redelivery, the handler the same items under a new message id.
    [Fact]
    public async Task CardsDeliveredTwice_OrSentTwice_AreStoredOnce()
    {
        var generated = Generated(Item(), Item());
        Broker.DropsDuplicates = false;
        try
        {
            var messageId = Guid.NewGuid();
            await PublishAsync(Broker, generated, messageId);
            await PublishAsync(Broker, generated, messageId);
            var again = await PublishAsync(Broker, generated);

            await HandledAsync(again);
            await HandledAsync(messageId);
            Assert.Equal(generated.Items.Select(item => item.ItemId).Order(), CardsOf(_alice).Select(card => card.Id).Order());
        }
        finally
        {
            Broker.DropsDuplicates = true;
        }
    }

    [Fact]
    public async Task BrokenItem_IsLoggedByItsId_TheOthersArrive()
    {
        var (good, broken) = (Item(), Item() with { Card = new GeneratedCard("", "Geheime Antwort") });

        await DeliverAsync(Generated(broken, good));

        Assert.Equal(good.ItemId, Assert.Single(CardsOf(_alice)).Id);
        var line = Assert.Single(service.Logs.Entries, entry => entry.Message.Contains($"{broken.ItemId}", StringComparison.Ordinal));
        Assert.DoesNotContain("Geheime Antwort", line.Text, StringComparison.Ordinal);
    }

    // The two events come from different streams, either may be first.
    [Fact]
    public async Task CardBeforeItsTopic_IsDue_OnceTheTopicIsKnown()
    {
        var item = Item();
        await DeliverAsync(Generated(item));
        Assert.Empty(await DueAsync());

        await DeliverAsync(new TopicsChanged(_alice, Guid.NewGuid(), Seed.Now, [_topic], []));

        Assert.Equal([item.ItemId], await DueAsync());
    }

    [Fact]
    public async Task DeletedDocument_TakesItsCardsAndTheirAnswers_OthersStay()
    {
        var bob = $"bob-{Guid.NewGuid():N}";
        await DeliverAsync(Generated(Item(), Item()));
        await DeliverAsync(Generated(Item()) with { UserId = bob });
        var elsewhere = Item();
        await DeliverAsync(Generated(elsewhere) with { DocumentId = Guid.NewGuid() });
        var own = await service.AddCardAsync(_alice);
        await AnswerAsync(CardsOf(_alice).First(card => card.DocumentId == _document));

        await DeliverAsync(new DocumentDeleted(_alice, _document));

        Assert.Equal(new[] { elsewhere.ItemId, own.Id }.Order(), CardsOf(_alice).Select(card => card.Id).Order());
        Assert.Equal(0, Query(db => db.Answers.IgnoreQueryFilters().Count(answer => answer.OwnerId == _alice)));
        Assert.Single(CardsOf(bob));
    }

    [Fact]
    public async Task DeletionDeliveredTwice_OrSentTwice_ChangesNothingMore()
    {
        await DeliverAsync(Generated(Item()));
        var own = await service.AddCardAsync(_alice);
        var deletion = new DocumentDeleted(_alice, _document);
        Broker.DropsDuplicates = false;
        try
        {
            var messageId = Guid.NewGuid();
            await PublishAsync(Broker, deletion, messageId);
            await PublishAsync(Broker, deletion, messageId);
            var again = await PublishAsync(Broker, deletion);

            await HandledAsync(again);
            await HandledAsync(messageId);
            Assert.Equal([own.Id], CardsOf(_alice).Select(card => card.Id));
            Assert.Equal(1, Query(db => db.DeletedDocuments.IgnoreQueryFilters().Count(document => document.OwnerId == _alice)));
        }
        finally
        {
            Broker.DropsDuplicates = true;
        }
    }

    [Fact]
    public async Task CardsAfterTheDeletion_DontComeBack()
    {
        await DeliverAsync(new DocumentDeleted(_alice, _document));

        await DeliverAsync(Generated(Item(), Item()));

        Assert.Empty(CardsOf(_alice));
    }

    // Each event comes in while the other one is between its look and its save.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CardsAndDeletionAtTheSameMoment_LeaveNoCard(bool cardsFirst)
    {
        var (generated, deletion) = (Generated(Item(), Item()), new DocumentDeleted(_alice, _document));
        var (first, second) = (Guid.NewGuid(), Guid.NewGuid());
        InMemoryTransport? broker = null;
        await using var host = service.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            var real = services.Single(entry => entry.ServiceType == typeof(IGeneratedCards)).ImplementationType!;
            services.AddScoped<IGeneratedCards>(provider => new SlowCards(
                (IGeneratedCards)ActivatorUtilities.CreateInstance(provider, real),
                cardsFirst,
                () => cardsFirst ? PublishAsync(broker!, deletion, second) : PublishAsync(broker!, generated, second)));
        }));
        broker = host.Services.GetRequiredService<InMemoryTransport>();

        await (cardsFirst ? PublishAsync(broker, generated, first) : PublishAsync(broker, deletion, first));

        await HandledAsync(first);
        await HandledAsync(second);
        Assert.Empty(CardsOf(_alice));
    }

    private static GeneratedItem Item() =>
        new(Guid.NewGuid(), ItemKind.Card, Guid.NewGuid(), Guid.NewGuid(), "simulated", "questions-9", null, new GeneratedCard("Was spaltet Licht?", "Wasser"));

    private ItemsGenerated Generated(params GeneratedItem[] items) => new(_alice, _document, 0, items, _topic);

    private async Task DeliverAsync<T>(T integrationEvent) => await HandledAsync(await PublishAsync(Broker, integrationEvent));

    private static async Task<Guid> PublishAsync<T>(InMemoryTransport broker, T integrationEvent, Guid? messageId = null)
    {
        var id = messageId ?? Guid.NewGuid();
        await broker.PublishAsync(
            new OutgoingMessage(EventRoute.For(typeof(T)).Subject, id, JsonSerializer.Serialize(integrationEvent, EventJson.Options), null), Cancel);
        return id;
    }

    // One inbox entry, every event here has one consumer.
    private async Task HandledAsync(Guid messageId)
    {
        var deadline = DateTime.UtcNow + Timeout;
        while (Query(db => db.Set<InboxMessage>().Count(entry => entry.MessageId == messageId)) != 1)
        {
            Assert.True(DateTime.UtcNow < deadline, "The event was not handled.");
            await Task.Delay(100, Cancel);
        }
    }

    private async Task AnswerAsync(Card card)
    {
        using var scope = service.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FlashcardsDbContext>();
        db.Answers.Add(Answer.Give(card, Domain.CardRating.Good, 1200, null, Seed.Now));
        await db.SaveChangesAsync(Cancel);
    }

    private async Task<CardDto> GetAsync(Guid id)
    {
        using var client = service.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Create(_alice));
        return (await client.GetFromJsonAsync<CardDto>($"/cards/{id}", Cancel))!;
    }

    private async Task<List<Guid>> DueAsync()
    {
        using var scope = service.Services.CreateScope();
        await using var db = new FlashcardsDbContext(
            scope.ServiceProvider.GetRequiredService<DbContextOptions<FlashcardsDbContext>>(), new FixedUser(_alice));
        return await db.DueCards(StudyDay.Of(Seed.Now)).Select(card => card.Id).ToListAsync(Cancel);
    }

    private List<Card> CardsOf(string user) => Query(db => db.Cards.IgnoreQueryFilters().AsNoTracking().Where(card => card.OwnerId == user).ToList());

    private T Query<T>(Func<FlashcardsDbContext, T> query)
    {
        using var scope = service.Services.CreateScope();
        return query(scope.ServiceProvider.GetRequiredService<FlashcardsDbContext>());
    }

    private sealed record CardDto(Guid Id, SourceDto? Source);

    private sealed record SourceDto(Guid DocumentId, Guid SectionId, string Model, string PromptVersion);

    private sealed class FixedUser(string id) : ICurrentUser
    {
        public string Id => id;
    }

    // Sends the other event after the look and gives it a second to get through.
    private sealed class SlowCards(IGeneratedCards inner, bool cardsFirst, Func<Task> other) : IGeneratedCards
    {
        public async Task<IReadOnlySet<Guid>> KnownAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
        {
            await LetInAsync(cardsFirst, cancellationToken);
            return await inner.KnownAsync(ids, cancellationToken);
        }

        public void Add(Card card) => inner.Add(card);

        public Task<bool> IsDocumentDeletedAsync(string ownerId, Guid documentId, CancellationToken cancellationToken) =>
            inner.IsDocumentDeletedAsync(ownerId, documentId, cancellationToken);

        public async Task RemoveDocumentAsync(string ownerId, Guid documentId, DateTime deletedAt, CancellationToken cancellationToken)
        {
            await inner.RemoveDocumentAsync(ownerId, documentId, deletedAt, cancellationToken);
            await LetInAsync(!cardsFirst, cancellationToken);
        }

        // Sent again on a retry, the broker drops the duplicate.
        private async Task LetInAsync(bool now, CancellationToken cancellationToken)
        {
            if (now)
            {
                await other();
                await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
            }
        }
    }
}