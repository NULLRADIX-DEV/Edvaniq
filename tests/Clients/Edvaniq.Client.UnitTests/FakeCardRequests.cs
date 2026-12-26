using Edvaniq.Client.Core;

namespace Edvaniq.Client.UnitTests;

// Nobody asked before, unless the test says so. The last answer repeats.
internal sealed class FakeCardRequests : ICardRequests
{
    private readonly Queue<CallOutcome<CardBatch>> requests = new();
    private readonly Queue<CallOutcome<CardBatch>> reads = new();

    public List<Guid> Requested { get; } = [];

    public List<Guid> Read { get; } = [];

    // While set, every request waits until the test opens it
    public TaskCompletionSource? RequestGate { get; set; }

    public static CallOutcome<CardBatch> Pending => Batch(CardBatchStatus.Pending);

    public static CallOutcome<CardBatch> Ready(int cards) => Batch(CardBatchStatus.Ready, cards);

    public static CallOutcome<CardBatch> Failed(string? reason, DateTime? at = null) => Batch(CardBatchStatus.Failed, 0, reason, at);

    public FakeCardRequests OnRequest(CallOutcome<CardBatch> outcome)
    {
        requests.Enqueue(outcome);
        return this;
    }

    public FakeCardRequests OnGet(CallOutcome<CardBatch> outcome)
    {
        reads.Enqueue(outcome);
        return this;
    }

    public async Task<CallOutcome<CardBatch>> RequestAsync(Guid topicId, CancellationToken cancellationToken = default)
    {
        Requested.Add(topicId);
        if (RequestGate is not null)
        {
            await RequestGate.Task.WaitAsync(cancellationToken);
        }

        return Next(requests, Pending);
    }

    public Task<CallOutcome<CardBatch>> GetAsync(Guid topicId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Read.Add(topicId);
        return Task.FromResult(Next(reads, new CallOutcome<CardBatch>(CallResult.NotFound)));
    }

    private static CallOutcome<CardBatch> Batch(CardBatchStatus status, int cards = 0, string? reason = null, DateTime? at = null) =>
        CallOutcome<CardBatch>.Ok(new CardBatch(status, cards, reason, at ?? DateTime.UtcNow));

    private static CallOutcome<CardBatch> Next(Queue<CallOutcome<CardBatch>> queue, CallOutcome<CardBatch> otherwise) =>
        queue.Count > 1 ? queue.Dequeue() : queue.Count == 1 ? queue.Peek() : otherwise;
}