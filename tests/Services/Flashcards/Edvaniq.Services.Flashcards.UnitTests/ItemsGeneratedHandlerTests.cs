using Edvaniq.Services.Content.Contracts;
using Edvaniq.Services.Flashcards.Application;
using Edvaniq.Services.Flashcards.Domain;

using Microsoft.Extensions.Logging;

namespace Edvaniq.Services.Flashcards.UnitTests;

// Takes over new cards of the event, leaves known ones, questions and broken items alone.
public class ItemsGeneratedHandlerTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 10, 0, 0, TimeSpan.Zero);

    private readonly FakeCards _cards = new();
    private readonly TopicsChangedHandlerTests.FakeDeletedTopics _deletedTopics = new();
    private readonly FakeLogger _logger = new();

    [Fact]
    public async Task NewCard_IsAddedWithUserTopicAndSource()
    {
        var item = Item();
        var generated = Event(item);

        await HandleAsync(generated);

        var card = Assert.Single(_cards.Added);
        Assert.Equal((item.ItemId, "alice", generated.TopicId), (card.Id, card.OwnerId, card.TopicId));
        Assert.Equal((item.Card!.Front, item.Card.Back), (card.Front, card.Back));
        Assert.Equal(CardOrigin.Generated, card.Origin);
        Assert.Equal(new CardSource(generated.DocumentId, item.SectionId, item.ModelId, item.PromptVersion), card.Source);
        Assert.Equal(Now.UtcDateTime, card.CreatedAt);
        Assert.Null(card.DueOn);
    }

    [Fact]
    public async Task KnownCard_IsNotAddedAgain_TheNewOneIs()
    {
        var (known, fresh) = (Item(), Item());
        _cards.Known.Add(known.ItemId);

        await HandleAsync(Event(known, fresh, fresh));

        Assert.Equal([fresh.ItemId], _cards.Added.Select(card => card.Id));
    }

    [Fact]
    public async Task Question_IsLeftToAssessment()
    {
        var question = Item() with { Kind = ItemKind.Question, Card = null, Question = new GeneratedQuestion("Frage", ["A", "B"], 0, "Erklärung", 1) };

        await HandleAsync(Event(question) with { TopicId = null });

        Assert.Empty(_cards.Added);
        Assert.Empty(_logger.Lines);
    }

    [Fact]
    public async Task CardsWithoutTopic_AreDroppedWithALogLine()
    {
        var generated = Event(Item()) with { TopicId = null };

        await HandleAsync(generated);

        Assert.Empty(_cards.Added);
        Assert.Contains($"{generated.DocumentId}", Assert.Single(_logger.Lines), StringComparison.Ordinal);
    }

    [Fact]
    public async Task CardsOfADeletedDocument_AreNotTakenOver()
    {
        var generated = Event(Item());
        _cards.Deleted.Add(("alice", generated.DocumentId));

        await HandleAsync(generated);

        Assert.Empty(_cards.Added);
    }

    public static TheoryData<string> BrokenItems =>
        ["no card", "blank front", "blank back", "front too long", "back too long", "blank model", "model too long", "prompt version too long"];

    [Theory]
    [MemberData(nameof(BrokenItems))]
    public async Task BrokenItem_IsLeftOutWithALogLine_TheOthersArrive(string broken)
    {
        var good = Item();
        var bad = Broken(Item(), broken);

        await HandleAsync(Event(bad, good));

        Assert.Equal([good.ItemId], _cards.Added.Select(card => card.Id));
        var line = Assert.Single(_logger.Lines);
        Assert.Contains($"{bad.ItemId}", line, StringComparison.Ordinal);
        Assert.DoesNotContain("Vorderseite", line, StringComparison.Ordinal);
        Assert.DoesNotContain("Rückseite", line, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CardsOfADeletedTopic_AreLeftOut()
    {
        var generated = Event(Item());
        _deletedTopics.Topics.Add(("alice", generated.TopicId!.Value, false));

        await HandleAsync(generated);

        Assert.Empty(_cards.Added);
    }

    private static GeneratedItem Broken(GeneratedItem item, string broken)
    {
        var card = item.Card!;
        return broken switch
        {
            "no card" => item with { Card = null },
            "blank front" => item with { Card = card with { Front = " " } },
            "blank back" => item with { Card = card with { Back = "" } },
            "front too long" => item with { Card = card with { Front = new string('x', Card.FrontMaxLength + 1) } },
            "back too long" => item with { Card = card with { Back = new string('x', Card.BackMaxLength + 1) } },
            "blank model" => item with { ModelId = "" },
            "model too long" => item with { ModelId = new string('x', Card.ModelIdMaxLength + 1) },
            "prompt version too long" => item with { PromptVersion = new string('x', Card.PromptVersionMaxLength + 1) },
            _ => throw new ArgumentOutOfRangeException(nameof(broken)),
        };
    }

    private Task HandleAsync(ItemsGenerated generated) =>
        new ItemsGeneratedHandler(_cards, _deletedTopics, new FixedClock(), _logger).HandleAsync(generated, TestContext.Current.CancellationToken);

    private static ItemsGenerated Event(params GeneratedItem[] items) => new("alice", Guid.NewGuid(), 0, items, Guid.NewGuid());

    private static GeneratedItem Item() =>
        new(Guid.NewGuid(), ItemKind.Card, Guid.NewGuid(), Guid.NewGuid(), "simulated", "questions-9", null, new GeneratedCard("Vorderseite", "Rückseite"));

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class FakeCards : IGeneratedCards
    {
        public HashSet<Guid> Known { get; } = [];

        public HashSet<(string OwnerId, Guid DocumentId)> Deleted { get; } = [];

        public List<Card> Added { get; } = [];

        public Task<IReadOnlySet<Guid>> KnownAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlySet<Guid>>(ids.Where(Known.Contains).ToHashSet());

        public void Add(Card card) => Added.Add(card);

        public Task<bool> IsDocumentDeletedAsync(string ownerId, Guid documentId, CancellationToken cancellationToken) =>
            Task.FromResult(Deleted.Contains((ownerId, documentId)));

        public Task RemoveDocumentAsync(string ownerId, Guid documentId, DateTime deletedAt, CancellationToken cancellationToken) =>
            throw new NotSupportedException("The handler never removes.");
    }

    private sealed class FakeLogger : ILogger<ItemsGeneratedHandler>
    {
        public List<string> Lines { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Lines.Add(formatter(state, exception));
    }
}