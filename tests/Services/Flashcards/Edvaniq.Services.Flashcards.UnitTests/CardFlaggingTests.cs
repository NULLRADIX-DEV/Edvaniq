using Edvaniq.BuildingBlocks.Application;
using Edvaniq.BuildingBlocks.Contracts;
using Edvaniq.Services.Flashcards.Application;
using Edvaniq.Services.Flashcards.Contracts;
using Edvaniq.Services.Flashcards.Domain;

using Microsoft.Extensions.Logging.Abstractions;

using CardRating = Edvaniq.Services.Flashcards.Domain.CardRating;

namespace Edvaniq.Services.Flashcards.UnitTests;

// #473: what a flag does when another request changes the cards at the same moment.
public class CardFlaggingTests
{
    private static readonly DateTime Now = new(2026, 12, 22, 9, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task LostSave_FlagsTheCard_WhenOnlyItsOtherDirectionIsGone()
    {
        var pair = Pair();
        var store = new Store(pair, [pair[0]]);

        Assert.True(await FlagAsync(store, pair[0].Id));

        Assert.Equal([pair[0].Id], store.Sent.Select(sent => sent.ItemId));
    }

    [Fact]
    public async Task LostSave_SendsNothing_WhenTheOtherRequestFlaggedBoth()
    {
        var pair = Pair();
        var store = new Store(pair, pair) { Meanwhile = () => pair.ToList().ForEach(card => card.Flag(Now)) };

        Assert.True(await FlagAsync(store, pair[0].Id));

        Assert.Empty(store.Sent);
    }

    [Fact]
    public async Task LostSave_ToAReview_StillFlagsBoth_AndSendsOneEventEach()
    {
        var pair = Pair();
        var store = new Store(pair, pair) { Meanwhile = () => pair[0].Review(CardRating.Good, Now) };

        Assert.True(await FlagAsync(store, pair[0].Id));

        Assert.Equal(pair.Select(card => card.Id), store.Sent.Select(sent => sent.ItemId));
    }

    [Fact]
    public async Task LostSave_FindsNoCard_WhenItIsGone()
    {
        var pair = Pair();
        var store = new Store(pair, []);

        Assert.False(await FlagAsync(store, pair[0].Id));

        Assert.Empty(store.Sent);
    }

    [Fact]
    public async Task CardThatKeepsChanging_FailsInsteadOfClaimingSuccess()
    {
        var pair = Pair();
        var store = new Store(pair, pair) { AlwaysLoses = true };

        await Assert.ThrowsAsync<InvalidOperationException>(() => FlagAsync(store, pair[0].Id));

        Assert.Empty(store.Sent);
    }

    // Each direction goes by its own release.
    [Fact]
    public async Task FlagAfterARelease_IsLater_EvenWhenTheClockWasSetBack()
    {
        var pair = Pair();
        var releasedAt = DateTime.UtcNow.AddHours(1);
        var store = new Store(pair, pair) { Releases = new Dictionary<Guid, DateTime> { [pair[0].Id] = releasedAt } };

        Assert.True(await FlagAsync(store, pair[0].Id));

        Assert.True(store.Sent.Single(sent => sent.ItemId == pair[0].Id).FlaggedAt > releasedAt);
        Assert.True(store.Sent.Single(sent => sent.ItemId == pair[1].Id).FlaggedAt < releasedAt);
    }

    private static IReadOnlyList<Card> Pair() => Card.CreateBothDirections("alice", Guid.NewGuid(), "Prisma", "prism", Now);

    private static Task<bool> FlagAsync(Store store, Guid id) =>
        new CardFlagging(store, store, TimeProvider.System, NullLogger<CardFlagging>.Instance).FlagAsync(id, null, TestContext.Current.CancellationToken);

    // Loses the first save, then finds what the other request left.
    private sealed class Store(IReadOnlyList<Card> before, IReadOnlyList<Card> after) : IFlaggedCards, IEventOutbox
    {
        private readonly List<ItemFlagged> pending = [];
        private bool lost;

        public List<ItemFlagged> Sent { get; } = [];

        public bool AlwaysLoses { get; init; }

        public IReadOnlyDictionary<Guid, DateTime> Releases { get; init; } = new Dictionary<Guid, DateTime>();

        public Action Meanwhile { get; init; } = () => { };

        // Fresh copies, a lost save must leave no trace on the stored cards.
        public Task<IReadOnlyList<Card>> FindBothDirectionsAsync(Guid id, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<Card>>([.. (lost ? after : before).Select(Copy)]);

        public Task<IReadOnlyDictionary<Guid, DateTime>> LastReleasesAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken) =>
            Task.FromResult(Releases);

        public Task<bool> SaveAsync(CancellationToken cancellationToken)
        {
            if (!lost || AlwaysLoses)
            {
                lost = true;
                pending.Clear();
                Meanwhile();
                return Task.FromResult(false);
            }

            Sent.AddRange(pending);
            return Task.FromResult(true);
        }

        public void Add(IIntegrationEvent integrationEvent) => pending.Add((ItemFlagged)integrationEvent);

        private static Card Copy(Card card)
        {
            var copy = Card.Create(card.Id, card.OwnerId, card.TopicId, card.Front, card.Back, card.CreatedAt);
            if (card.FlaggedAt is { } flaggedAt)
            {
                copy.Flag(flaggedAt);
            }

            return copy;
        }
    }
}