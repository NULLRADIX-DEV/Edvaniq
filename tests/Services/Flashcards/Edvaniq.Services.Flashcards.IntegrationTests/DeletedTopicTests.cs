using System.Text.Json;

using Edvaniq.BuildingBlocks.Contracts;
using Edvaniq.BuildingBlocks.Messaging;
using Edvaniq.Services.Content.Contracts;
using Edvaniq.Services.Flashcards.Application;
using Edvaniq.Services.Flashcards.Domain;
using Edvaniq.Services.Flashcards.Infrastructure;
using Edvaniq.Services.Knowledge.Contracts;

using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using DeletedTopic = Edvaniq.Services.Flashcards.Domain.DeletedTopic;

namespace Edvaniq.Services.Flashcards.IntegrationTests;

// #499 and #436: only a topic Knowledge calls deleted takes its cards along.
public sealed class DeletedTopicTests(ServiceFactory service) : IClassFixture<ServiceFactory>
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private readonly string _alice = $"alice-{Guid.NewGuid():N}";
    private readonly Guid _goal = Guid.NewGuid();
    private readonly Guid _topic = Guid.NewGuid();

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private InMemoryTransport Broker => service.Services.GetRequiredService<InMemoryTransport>();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DeletedTopic_TakesItsCardsAndTheirAnswers_OwnOnesOnlyOnRequest(bool ownToo)
    {
        var bob = $"bob-{Guid.NewGuid():N}";
        await DeliverAsync(State(0, _topic));
        var own = await AddAsync(Own(_alice, _topic));
        await AddAsync(Generated(_alice, _topic));
        await AddAsync(Mistake(_alice, _topic));
        var elsewhere = await AddAsync(Generated(_alice, Guid.NewGuid()));
        var ofBob = await AddAsync(Generated(bob, _topic));

        await DeliverAsync(State(1) with { DeletedTopics = [new(_topic, ownToo)] });

        Guid[] left = ownToo ? [elsewhere.Id] : [elsewhere.Id, own.Id];
        Assert.Equal(left.Order(), CardsOf(_alice).Select(card => card.Id).Order());
        Assert.Equal(left.Length, Query(db => db.Answers.IgnoreQueryFilters().Count(answer => answer.OwnerId == _alice)));
        Assert.Equal([ofBob.Id], CardsOf(bob).Select(card => card.Id));
        Assert.Empty(KnownTo(_alice));
    }

    // What Knowledge sends for a deleted learning goal.
    [Fact]
    public async Task DeletedGoal_TakesTheCardsOfAllItsTopics()
    {
        var second = Guid.NewGuid();
        await DeliverAsync(State(0, _topic, second));
        await AddAsync(Generated(_alice, _topic));
        await AddAsync(Mistake(_alice, second));
        await AddAsync(Own(_alice, second));

        await DeliverAsync(State(1) with { DeletedTopics = [new(_topic, true), new(second, true)] });

        Assert.Empty(CardsOf(_alice));
    }

    [Fact]
    public async Task OutdatedState_StillDeletes()
    {
        await DeliverAsync(State(5, _topic));
        await AddAsync(Generated(_alice, _topic));

        await DeliverAsync(State(1) with { DeletedTopics = [new(_topic, false)] });

        Assert.Empty(CardsOf(_alice));
        Assert.Empty(KnownTo(_alice));
    }

    // The old goal forgets the topic before the new one names it.
    [Fact]
    public async Task MissingOrMovedTopic_KeepsItsCardsAndHistory()
    {
        await DeliverAsync(State(0, _topic));
        var card = await AddAsync(Generated(_alice, _topic));

        await DeliverAsync(State(1));
        Assert.Equal(card.Id, Assert.Single(CardsOf(_alice)).Id);
        await DeliverAsync(State(2, _topic) with { LearningGoalId = Guid.NewGuid() });

        AssertUnchanged(card);
        Assert.Equal([_topic], KnownTo(_alice));
    }

    // A new name is no part of the event, the state only gets a newer time.
    [Fact]
    public async Task RenamedTopic_KeepsItsCardsAndHistory()
    {
        await DeliverAsync(State(0, _topic));
        var card = await AddAsync(Own(_alice, _topic));

        await DeliverAsync(State(1, _topic));

        AssertUnchanged(card);
    }

    // The second deletion can't change what the first one said about the user's own cards.
    [Fact]
    public async Task DeletionDeliveredTwice_OrSentTwice_ChangesNothingMore()
    {
        await AddAsync(Generated(_alice, _topic));
        var own = await AddAsync(Own(_alice, _topic));
        var deletion = State(1) with { DeletedTopics = [new(_topic, false)] };
        Broker.DropsDuplicates = false;
        try
        {
            var messageId = Guid.NewGuid();
            await PublishAsync(Broker, deletion, messageId);
            await PublishAsync(Broker, deletion, messageId);
            var again = await PublishAsync(Broker, deletion with { DeletedTopics = [new(_topic, true)] });

            await HandledAsync(again);
            await HandledAsync(messageId);
            Assert.Equal([own.Id], CardsOf(_alice).Select(card => card.Id));
            Assert.Equal(1, Query(db => db.DeletedTopics.IgnoreQueryFilters().Count(topic => topic.OwnerId == _alice)));
        }
        finally
        {
            Broker.DropsDuplicates = true;
        }
    }

    [Fact]
    public async Task LateEvents_BringNeitherTheTopicNorItsCardsBack()
    {
        await DeliverAsync(State(1) with { DeletedTopics = [new(_topic, false)] });

        await DeliverAsync(Items());
        await DeliverAsync(State(0, _topic) with { LearningGoalId = Guid.NewGuid() });

        Assert.Empty(CardsOf(_alice));
        Assert.Empty(KnownTo(_alice));
    }

    // Each event comes in while the other one is between its look and its save.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CardsAndDeletionAtTheSameMoment_LeaveNoCard(bool cardsFirst)
    {
        var (items, deletion) = (Items(), State(1) with { DeletedTopics = [new(_topic, false)] });
        var (first, second) = (Guid.NewGuid(), Guid.NewGuid());
        InMemoryTransport? broker = null;
        await using var host = service.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            var real = services.Single(entry => entry.ServiceType == typeof(IDeletedTopics)).ImplementationType!;
            services.AddScoped<IDeletedTopics>(provider => new SlowTopics(
                (IDeletedTopics)ActivatorUtilities.CreateInstance(provider, real),
                cardsFirst,
                () => cardsFirst ? PublishAsync(broker!, deletion, second) : PublishAsync(broker!, items, second)));
        }));
        broker = host.Services.GetRequiredService<InMemoryTransport>();

        await (cardsFirst ? PublishAsync(broker, items, first) : PublishAsync(broker, deletion, first));

        await HandledAsync(first);
        await HandledAsync(second);
        Assert.Empty(CardsOf(_alice));
    }

    [Fact]
    public async Task Marker_IsForgottenAfterThirtyDays()
    {
        var now = service.Services.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime;
        await service.AddDeletedTopicAsync(_alice, now.AddDays(-DeletedTopic.RetentionDays).AddHours(-1));
        await service.AddDeletedTopicAsync(_alice, now.AddDays(-DeletedTopic.RetentionDays).AddHours(1));

        service.Services.GetRequiredService<DeletedTopicRetention>().RunOnce();

        var left = Assert.Single(Query(db => db.DeletedTopics.IgnoreQueryFilters().AsNoTracking().Where(topic => topic.OwnerId == _alice).ToList()));
        Assert.True(left.DeletedAt > now.AddDays(-DeletedTopic.RetentionDays));
    }

    private static CardSource Source() => new(Guid.NewGuid(), Guid.NewGuid(), "simulated", "questions-9");

    private static Card Own(string owner, Guid topic) => Card.Create(Guid.NewGuid(), owner, topic, "Frage", "Antwort", Seed.Now);

    private static Card Generated(string owner, Guid topic) =>
        Card.CreateGenerated(Guid.NewGuid(), owner, topic, "Frage", "Antwort", Source(), Seed.Now);

    private static Card Mistake(string owner, Guid topic) =>
        Card.CreateMistake(owner, topic, Guid.NewGuid(), "Frage", "Antwort", "Darum.", Source(), Seed.Now);

    private TopicsChanged State(int seconds, params Guid[] topics) => new(_alice, _goal, Seed.Now.AddSeconds(seconds), topics, []);

    private ItemsGenerated Items() => new(
        _alice,
        Guid.NewGuid(),
        0,
        [new(Guid.NewGuid(), ItemKind.Card, Guid.NewGuid(), Guid.NewGuid(), "simulated", "questions-9", null, new GeneratedCard("Frage", "Antwort"))],
        _topic);

    private void AssertUnchanged(Card card)
    {
        var stored = Assert.Single(CardsOf(_alice));
        Assert.Equal((card.Id, card.TopicId, card.DueOn, card.ReviewCount), (stored.Id, stored.TopicId, stored.DueOn, stored.ReviewCount));
        Assert.NotNull(stored.DueOn);
    }

    // Reviewed once, so there is a history to lose.
    private async Task<Card> AddAsync(Card card)
    {
        using var scope = service.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FlashcardsDbContext>();
        db.Cards.Add(card);
        db.Answers.Add(Answer.Give(card, CardRating.Good, 1200, null, Seed.Now));
        await db.SaveChangesAsync(Cancel);
        return card;
    }

    private async Task DeliverAsync<T>(T integrationEvent) => await HandledAsync(await PublishAsync(Broker, integrationEvent));

    private static async Task<Guid> PublishAsync<T>(InMemoryTransport broker, T integrationEvent, Guid? messageId = null)
    {
        var id = messageId ?? Guid.NewGuid();
        await broker.PublishAsync(
            new OutgoingMessage(EventRoute.For(typeof(T)).Subject, id, JsonSerializer.Serialize(integrationEvent, EventJson.Options), null), Cancel);
        return id;
    }

    private async Task HandledAsync(Guid messageId)
    {
        var deadline = DateTime.UtcNow + Timeout;
        while (Query(db => db.Set<InboxMessage>().Count(entry => entry.MessageId == messageId)) != 1)
        {
            Assert.True(DateTime.UtcNow < deadline, "The event was not handled.");
            await Task.Delay(100, Cancel);
        }
    }

    private List<Card> CardsOf(string user) => Query(db => db.Cards.IgnoreQueryFilters().AsNoTracking().Where(card => card.OwnerId == user).ToList());

    private List<Guid> KnownTo(string user) =>
        Query(db => db.KnownTopics.IgnoreQueryFilters().Where(topic => topic.OwnerId == user).Select(topic => topic.TopicId).ToList());

    private T Query<T>(Func<FlashcardsDbContext, T> query)
    {
        using var scope = service.Services.CreateScope();
        return query(scope.ServiceProvider.GetRequiredService<FlashcardsDbContext>());
    }

    // Sends the other event after the look and gives it a second to get through.
    private sealed class SlowTopics(IDeletedTopics inner, bool cardsFirst, Func<Task> other) : IDeletedTopics
    {
        public async Task<bool> IsDeletedAsync(string ownerId, Guid topicId, CancellationToken cancellationToken)
        {
            var deleted = await inner.IsDeletedAsync(ownerId, topicId, cancellationToken);
            await LetInAsync(cardsFirst, cancellationToken);
            return deleted;
        }

        public Task<IReadOnlySet<Guid>> AmongAsync(string ownerId, IReadOnlyCollection<Guid> topicIds, CancellationToken cancellationToken) =>
            inner.AmongAsync(ownerId, topicIds, cancellationToken);

        public async Task DeleteAsync(string ownerId, Guid topicId, bool ownCards, DateTime deletedAt, CancellationToken cancellationToken)
        {
            await inner.DeleteAsync(ownerId, topicId, ownCards, deletedAt, cancellationToken);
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