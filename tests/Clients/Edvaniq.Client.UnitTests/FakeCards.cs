using Edvaniq.Client.Core;

namespace Edvaniq.Client.UnitTests;

// Answers from what the test set up and remembers what it was asked
internal sealed class FakeCards : ICards
{
    private readonly Queue<CallOutcome<SavedCard>> answers = new();
    private readonly Queue<CallOutcome<CardPage>> pages = new();
    private readonly Queue<CallOutcome<IReadOnlyList<TopicCardCount>>> counts = new();

    public List<Guid> Saved { get; } = [];

    // Holds saving back until set
    public TaskCompletionSource? Gate { get; init; }

    public CancellationToken LastToken { get; private set; }

    // Every card after these is new
    public FakeCards Answer(CallOutcome<SavedCard> outcome)
    {
        answers.Enqueue(outcome);
        return this;
    }

    public List<(Guid TopicId, string? Origin, string? Cursor)> PagesAsked { get; } = [];

    public List<(Guid CardId, ReportReason? Reason)> Flagged { get; } = [];

    // What every report brings back
    public CallResult FlagResult { get; set; } = CallResult.Ok;

    // The last one repeats
    public FakeCards Counts(params TopicCardCount[] topics) => Counts(CallOutcome<IReadOnlyList<TopicCardCount>>.Ok(topics));

    public FakeCards Counts(CallOutcome<IReadOnlyList<TopicCardCount>> outcome)
    {
        counts.Enqueue(outcome);
        return this;
    }

    // Each page comes once, after that every topic is empty
    public FakeCards Page(string? next, params CardInfo[] cards) => Page(CallOutcome<CardPage>.Ok(new CardPage(cards, next)));

    public FakeCards Page(CallOutcome<CardPage> outcome)
    {
        pages.Enqueue(outcome);
        return this;
    }

    public async Task<CallOutcome<SavedCard>> SaveAnswerAsync(Guid answerId, CancellationToken cancellationToken = default)
    {
        Saved.Add(answerId);
        LastToken = cancellationToken;
        if (Gate is not null)
        {
            await Gate.Task;
        }

        return answers.Count > 0 ? answers.Dequeue() : CallOutcome<SavedCard>.Ok(new SavedCard());
    }

    public Task<CallOutcome<IReadOnlyList<TopicCardCount>>> CountAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(counts.Count > 1 ? counts.Dequeue()
            : counts.Count == 1 ? counts.Peek()
            : CallOutcome<IReadOnlyList<TopicCardCount>>.Ok([]));

    public Task<CallOutcome<CardPage>> PageAsync(
        Guid topicId, string? origin = null, string? cursor = null, CancellationToken cancellationToken = default)
    {
        PagesAsked.Add((topicId, origin, cursor));
        return Task.FromResult(pages.Count > 0 ? pages.Dequeue() : CallOutcome<CardPage>.Ok(new CardPage([])));
    }

    private readonly Queue<CallOutcome<CardsWithoutTopic>> loose = new();
    private readonly Queue<CallOutcome<MovedCards>> moves = new();

    // Without a card for every card at once
    public List<(CardInfo? Card, Guid TopicId)> Moved { get; } = [];

    public int LooseCalls { get; private set; }

    // The last one repeats
    public FakeCards WithoutTopic(params CardInfo[] cards) => WithoutTopic(cards.Length, cards);

    public FakeCards WithoutTopic(int count, params CardInfo[] cards) =>
        WithoutTopic(CallOutcome<CardsWithoutTopic>.Ok(new CardsWithoutTopic(count, cards)));

    public FakeCards WithoutTopic(CallOutcome<CardsWithoutTopic> outcome)
    {
        loose.Enqueue(outcome);
        return this;
    }

    // Every move after these takes one card along
    public FakeCards Move(CallOutcome<MovedCards> outcome)
    {
        moves.Enqueue(outcome);
        return this;
    }

    public Task<CallOutcome<CardsWithoutTopic>> WithoutTopicAsync(CancellationToken cancellationToken = default)
    {
        LooseCalls++;
        return Task.FromResult(loose.Count > 1 ? loose.Dequeue()
            : loose.Count == 1 ? loose.Peek()
            : CallOutcome<CardsWithoutTopic>.Ok(new CardsWithoutTopic(0, [])));
    }

    public Task<CallOutcome<MovedCards>> AssignAllAsync(Guid topicId, CancellationToken cancellationToken = default) => MoveAsync(null, topicId);

    public Task<CallOutcome<MovedCards>> MoveAsync(CardInfo? card, Guid topicId, CancellationToken cancellationToken = default)
    {
        Moved.Add((card, topicId));
        return Task.FromResult(moves.Count > 0 ? moves.Dequeue() : CallOutcome<MovedCards>.Ok(new MovedCards(1)));
    }

    public Task<CallOutcome<bool>> FlagAsync(Guid cardId, ReportReason? reason, CancellationToken cancellationToken = default)
    {
        Flagged.Add((cardId, reason));
        return Task.FromResult(new CallOutcome<bool>(FlagResult));
    }
}