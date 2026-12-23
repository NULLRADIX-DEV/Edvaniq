using Edvaniq.Client.Core;

namespace Edvaniq.Client.UnitTests;

// Answers requests and reads per length with their queues in order and repeats the last answer after that. Remembers
// what it was asked.
internal sealed class FakeTopicSummaries : ITopicSummaries
{
    private readonly Dictionary<SummaryLength, Queue<CallOutcome<TopicSummary>>> requests = [];
    private readonly Dictionary<SummaryLength, Queue<CallOutcome<TopicSummary>>> reads = [];

    public List<SummaryLength> Requested { get; } = [];

    public List<SummaryLength> Read { get; } = [];

    // While set, every request waits until the test opens it.
    public TaskCompletionSource? RequestGate { get; set; }

    // The same for every read.
    public TaskCompletionSource? ReadGate { get; set; }

    public FakeTopicSummaries OnRequest(SummaryLength length, CallOutcome<TopicSummary> outcome)
    {
        Queue(requests, length).Enqueue(outcome);
        return this;
    }

    public FakeTopicSummaries OnRequest(TopicSummary summary) => OnRequest(summary.Length, CallOutcome<TopicSummary>.Ok(summary));

    public FakeTopicSummaries OnGet(SummaryLength length, CallOutcome<TopicSummary> outcome)
    {
        Queue(reads, length).Enqueue(outcome);
        return this;
    }

    public FakeTopicSummaries OnGet(TopicSummary summary) => OnGet(summary.Length, CallOutcome<TopicSummary>.Ok(summary));

    public async Task<CallOutcome<TopicSummary>> RequestAsync(Guid topicId, SummaryLength length, CancellationToken cancellationToken = default)
    {
        Requested.Add(length);
        var next = Next(requests, length);
        if (RequestGate is not null)
        {
            await RequestGate.Task;
        }

        return next;
    }

    public async Task<CallOutcome<TopicSummary>> GetAsync(Guid topicId, SummaryLength length, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Read.Add(length);
        await Task.Yield();
        if (ReadGate is not null)
        {
            await ReadGate.Task;
        }

        return Next(reads, length);
    }

    private readonly Queue<CallOutcome<bool>> flags = new();

    public List<(Guid TopicId, SummaryLength Length, ReportReason? Reason)> Flagged { get; } = [];

    // While set, every report waits until the test opens it.
    public TaskCompletionSource? FlagGate { get; set; }

    public FakeTopicSummaries Flag(CallOutcome<bool> outcome)
    {
        flags.Enqueue(outcome);
        return this;
    }

    public async Task<CallOutcome<bool>> FlagAsync(Guid topicId, SummaryLength length, ReportReason? reason, CancellationToken cancellationToken = default)
    {
        Flagged.Add((topicId, length, reason));
        if (FlagGate is not null)
        {
            await FlagGate.Task;
        }

        return flags.Count > 1 ? flags.Dequeue() : flags.Count == 1 ? flags.Peek() : CallOutcome<bool>.Ok(true);
    }

    private static Queue<CallOutcome<TopicSummary>> Queue(Dictionary<SummaryLength, Queue<CallOutcome<TopicSummary>>> all, SummaryLength length) =>
        all.TryGetValue(length, out var queue) ? queue : all[length] = new();

    private static CallOutcome<TopicSummary> Next(Dictionary<SummaryLength, Queue<CallOutcome<TopicSummary>>> all, SummaryLength length) =>
        all.TryGetValue(length, out var queue) && queue.Count > 0
            ? queue.Count > 1 ? queue.Dequeue() : queue.Peek()
            : CallOutcome<TopicSummary>.Failed();
}