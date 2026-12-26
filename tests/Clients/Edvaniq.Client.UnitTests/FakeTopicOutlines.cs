using Edvaniq.Client.Core;

namespace Edvaniq.Client.UnitTests;

// Answers each call from its queue and repeats the last answer after that.
internal sealed class FakeTopicOutlines : ITopicOutlines
{
    public Queue<CallOutcome<TopicOutline>> Latest { get; } = new();

    public Queue<CallOutcome<TopicOutline>> Requests { get; } = new();

    public Queue<CallOutcome<OutlineConfirmation>> Confirmations { get; } = new();

    public int Looks { get; private set; }

    public List<OutlineRequest> Requested { get; } = [];

    public List<(Guid Id, string[] Topics)> Confirmed { get; } = [];

    // Set, a confirmation waits for it.
    public TaskCompletionSource? HoldConfirm { get; set; }

    public Task<CallOutcome<TopicOutline>> LatestAsync(Guid learningGoalId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Looks++;
        return Task.FromResult(Next(Latest, new CallOutcome<TopicOutline>(CallResult.NotFound)));
    }

    public Task<CallOutcome<TopicOutline>> RequestAsync(OutlineRequest request, CancellationToken cancellationToken = default)
    {
        Requested.Add(request);
        return Task.FromResult(Next(Requests, CallOutcome<TopicOutline>.Failed()));
    }

    public async Task<CallOutcome<OutlineConfirmation>> ConfirmAsync(
        Guid id, IReadOnlyList<OutlineTopic> topics, CancellationToken cancellationToken = default)
    {
        Confirmed.Add((id, Lines(topics)));
        if (HoldConfirm is { } hold)
        {
            await hold.Task;
        }

        return Next(Confirmations, CallOutcome<OutlineConfirmation>.Failed());
    }

    // "Zelle: Kern, Membran", easy to compare.
    public static string[] Lines(IReadOnlyList<OutlineTopic> topics) =>
        [.. topics.Select(topic => topic.Subtopics.Count == 0 ? topic.Name : $"{topic.Name}: {string.Join(", ", topic.Subtopics)}")];

    private static T Next<T>(Queue<T> queue, T otherwise) =>
        queue.Count > 1 ? queue.Dequeue() : queue.Count == 1 ? queue.Peek() : otherwise;
}