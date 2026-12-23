using Edvaniq.Services.LearningEngine.Application;
using Edvaniq.Services.LearningEngine.Domain;

namespace Edvaniq.Services.LearningEngine.UnitTests;

// A flagged question or card is kept once per user
public sealed class ItemFlaggedHandlerTests
{
    private static readonly DateTime FlaggedAt = new(2026, 12, 23, 9, 0, 0, DateTimeKind.Utc);

    private static readonly Guid Item = Guid.NewGuid();

    private static readonly Guid Topic = Guid.NewGuid();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FlaggedItem_IsKeptWithEveryField(bool card)
    {
        var items = new FakeItems();

        await HandleAsync(items, card);

        var item = Assert.Single(items.Added);
        Assert.Equal(("alice", Item), items.AskedFor);
        Assert.Equal(("alice", Item, Topic, FlaggedAt), (item.OwnerId, item.ItemId, item.TopicId, item.FlaggedAt));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task KnownItem_AddsNothing(bool card)
    {
        var items = new FakeItems { Exists = true };

        await HandleAsync(items, card);

        Assert.Empty(items.Added);
    }

    private static Task HandleAsync(FakeItems items, bool card) => card
        ? new CardFlaggedHandler(items).HandleAsync(
            new Flashcards.Contracts.ItemFlagged("alice", Item, Topic, FlaggedAt), TestContext.Current.CancellationToken)
        : new QuestionFlaggedHandler(items).HandleAsync(
            new Assessment.Contracts.ItemFlagged("alice", Item, Topic, FlaggedAt), TestContext.Current.CancellationToken);

    private sealed class FakeItems : IFlaggedItems
    {
        public bool Exists { get; init; }

        public (string OwnerId, Guid ItemId)? AskedFor { get; private set; }

        public List<FlaggedItem> Added { get; } = [];

        public Task<bool> ExistsAsync(string ownerId, Guid itemId, CancellationToken cancellationToken)
        {
            AskedFor = (ownerId, itemId);
            return Task.FromResult(Exists);
        }

        public void Add(FlaggedItem item) => Added.Add(item);
    }
}