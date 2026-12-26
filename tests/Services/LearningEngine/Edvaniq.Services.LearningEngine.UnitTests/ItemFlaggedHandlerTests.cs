using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

using Edvaniq.BuildingBlocks.Contracts;
using Edvaniq.Services.LearningEngine.Application;
using Edvaniq.Services.LearningEngine.Domain;
using Edvaniq.Testing;

namespace Edvaniq.Services.LearningEngine.UnitTests;

// A flagged question or card is kept once per user
public sealed class ItemFlaggedHandlerTests
{
    private static readonly DateTime FlaggedAt = new(2026, 12, 23, 9, 0, 0, DateTimeKind.Utc);

    private static readonly Guid Item = Guid.NewGuid();

    private static readonly Guid Topic = Guid.NewGuid();

    public static TheoryData<string, string, bool> Samples =>
        [.. new[] { "Assessment.ItemFlagged", "Flashcards.ItemFlagged" }.SelectMany(name => EventSamples.For(name)
            .SelectMany(sample => new[] { (name, sample.Name, false), (name, sample.Name, true) }))];

    [Theory]
    [MemberData(nameof(Samples))]
    public async Task Sample_IsReadWithEveryTime(string name, string file, bool fromANewerSender)
    {
        var message = JsonNode.Parse(EventSamples.For(name).Single(sample => sample.Name == file).Json)!.AsObject();
        if (fromANewerSender)
        {
            message["addedLater"] = JsonValue.Create("a field this receiver doesn't know");
        }

        var items = new FakeItems();
        await (name == "Flashcards.ItemFlagged"
            ? new CardFlaggedHandler(items, new FakeDeletedTopics()).HandleAsync(
                message.Deserialize<Flashcards.Contracts.ItemFlagged>(EventJson.Options)!, TestContext.Current.CancellationToken)
            : new QuestionFlaggedHandler(items, new FakeDeletedTopics()).HandleAsync(
                message.Deserialize<Assessment.Contracts.ItemFlagged>(EventJson.Options)!, TestContext.Current.CancellationToken));

        var item = Assert.Single(items.Added);
        Assert.Equal(
            (message["userId"]!.GetValue<string>(), message["itemId"]!.GetValue<string>(), message["topicId"]!.GetValue<string>()),
            (item.OwnerId, item.ItemId.ToString(), item.TopicId.ToString()));
        Assert.Equal((Time("flaggedAt"), Time("releasedAt"), Time("resetAt")), (item.FlaggedAt, item.ReleasedAt, item.ResetAt));

        DateTime? Time(string field) => message[field] is { } sent
            ? DateTime.Parse(sent.GetValue<string>(), CultureInfo.InvariantCulture).ToUniversalTime()
            : null;
    }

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
    public async Task KnownItem_TakesTheNewerFlag_AndAddsNothing(bool card)
    {
        var known = FlaggedItem.Create("alice", Item, Guid.NewGuid(), FlaggedAt.AddHours(-2), FlaggedAt.AddHours(-1));
        var items = new FakeItems { Known = known };

        await HandleAsync(items, card);

        Assert.Empty(items.Added);
        Assert.Equal((Topic, FlaggedAt, FlaggedAt.AddHours(-1)), (known.TopicId, known.FlaggedAt, known.ReleasedAt));
    }

    [Fact]
    public async Task Reset_OfAFlaggedCard_OnlyAddsItsTime()
    {
        var known = FlaggedItem.Create("alice", Item, Topic, FlaggedAt);
        var (created, resetAt) = (FlaggedAt.AddDays(-1), FlaggedAt.AddHours(1));

        await new CardFlaggedHandler(new FakeItems { Known = known }, new FakeDeletedTopics()).HandleAsync(
            new Flashcards.Contracts.ItemFlagged("alice", Item, Topic, created, created, resetAt), TestContext.Current.CancellationToken);

        Assert.Equal((FlaggedAt, resetAt, DateTime.MaxValue), (known.FlaggedAt, known.ResetAt, known.ExcludedUntil));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Release_IsKeptWithItsTime(bool card)
    {
        var items = new FakeItems();

        await HandleAsync(items, card, releasedAt: FlaggedAt.AddHours(1));

        Assert.Equal((FlaggedAt, FlaggedAt.AddHours(1)), (Assert.Single(items.Added).FlaggedAt, items.Added[0].ReleasedAt));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DeletedTopic_KeepsNoFlag(bool card)
    {
        var items = new FakeItems();

        await HandleAsync(items, card, new FakeDeletedTopics(Topic));

        Assert.Empty(items.Added);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DeletedTopic_WithAnswersOnAnotherOne_KeepsTheFlagThere(bool card)
    {
        var items = new FakeItems();
        var other = Guid.NewGuid();

        await HandleAsync(items, card, new FakeDeletedTopics(Topic) { RemainingTopic = other });

        Assert.Equal((other, FlaggedAt), (Assert.Single(items.Added).TopicId, items.Added[0].FlaggedAt));
    }

    [Fact]
    public async Task DeletedTopic_StillUpdatesAFlagKeptOnAnotherOne()
    {
        var other = Guid.NewGuid();
        var known = FlaggedItem.Create("alice", Item, other, FlaggedAt.AddHours(-2), FlaggedAt.AddHours(-1));

        await HandleAsync(new FakeItems { Known = known }, card: true, new FakeDeletedTopics(Topic));

        Assert.Equal((other, FlaggedAt), (known.TopicId, known.FlaggedAt));
    }

    private static Task HandleAsync(FakeItems items, bool card, FakeDeletedTopics? deleted = null, DateTime? releasedAt = null) => card
        ? new CardFlaggedHandler(items, deleted ?? new FakeDeletedTopics()).HandleAsync(
            new Flashcards.Contracts.ItemFlagged("alice", Item, Topic, FlaggedAt, releasedAt), TestContext.Current.CancellationToken)
        : new QuestionFlaggedHandler(items, deleted ?? new FakeDeletedTopics()).HandleAsync(
            new Assessment.Contracts.ItemFlagged("alice", Item, Topic, FlaggedAt, releasedAt), TestContext.Current.CancellationToken);

    private sealed class FakeItems : IFlaggedItems
    {
        public FlaggedItem? Known { get; init; }

        public (string OwnerId, Guid ItemId)? AskedFor { get; private set; }

        public List<FlaggedItem> Added { get; } = [];

        public Task<FlaggedItem?> FindAsync(string ownerId, Guid itemId, CancellationToken cancellationToken)
        {
            AskedFor = (ownerId, itemId);
            return Task.FromResult(Known);
        }

        public void Add(FlaggedItem item) => Added.Add(item);
    }
}