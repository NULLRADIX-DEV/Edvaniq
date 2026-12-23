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

    private readonly Queue<CallOutcome<TodaysCards>> todays = new();
    private readonly Queue<CallOutcome<ReviewedCard>> reviews = new();

    public List<(Guid? Topic, int? Limit)> Listed { get; } = [];

    public List<CardReview> Reviewed { get; } = [];

    public Queue<TaskCompletionSource> ListGates { get; } = new();

    public TaskCompletionSource? ReviewGate { get; set; }

    public FakeCards Today(int remaining, params CardInfo[] cards) => Today(CallOutcome<TodaysCards>.Ok(new TodaysCards(cards, remaining)));

    public FakeCards Today(CallOutcome<TodaysCards> outcome)
    {
        todays.Enqueue(outcome);
        return this;
    }

    public FakeCards Review(CallOutcome<ReviewedCard> outcome)
    {
        reviews.Enqueue(outcome);
        return this;
    }

    // Nothing due once the queue is empty
    public async Task<CallOutcome<TodaysCards>> ListTodayAsync(Guid? topicId = null, int? limit = null, CancellationToken cancellationToken = default)
    {
        Listed.Add((topicId, limit));
        var outcome = todays.Count > 0 ? todays.Dequeue() : CallOutcome<TodaysCards>.Ok(new TodaysCards([], 0));
        if (ListGates.Count > 0)
        {
            await ListGates.Dequeue().Task;
        }

        return outcome;
    }

    // Stores what was sent once the queue is empty
    public async Task<CallOutcome<ReviewedCard>> ReviewAsync(CardReview review, CancellationToken cancellationToken = default)
    {
        Reviewed.Add(review);
        if (ReviewGate is not null)
        {
            await ReviewGate.Task;
        }

        return reviews.Count > 0 ? reviews.Dequeue() : CallOutcome<ReviewedCard>.Ok(new ReviewedCard(review.Rating, review.Number + 1));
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

    public Task<CallOutcome<bool>> FlagAsync(Guid cardId, ReportReason? reason, CancellationToken cancellationToken = default)
    {
        Flagged.Add((cardId, reason));
        return Task.FromResult(new CallOutcome<bool>(FlagResult));
    }
}