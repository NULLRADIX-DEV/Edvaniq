using Edvaniq.Client.Core;

namespace Edvaniq.Client.UnitTests;

// Answers each start with the next outcome of its queue and repeats the last. Remembers what it was asked.
internal sealed class FakeCheckQuestions : ICheckQuestions
{
    private readonly Queue<CallOutcome<CheckQuestions>> starts = new();

    public List<(Guid TopicId, Guid? SessionId)> Started { get; } = [];

    // What the session already has, null for nothing begun or a failed call.
    public CheckQuestions? Begun { get; set; }

    public List<(Guid TopicId, Guid SessionId)> LookedFor { get; } = [];

    // While set, looking for begun questions waits until the test opens it.
    public TaskCompletionSource? BegunGate { get; set; }

    // While set, every start waits until the test opens it.
    public TaskCompletionSource? Gate { get; set; }

    public FakeCheckQuestions Start(CallOutcome<CheckQuestions> outcome)
    {
        starts.Enqueue(outcome);
        return this;
    }

    public FakeCheckQuestions Start(CheckQuestions checks) => Start(CallOutcome<CheckQuestions>.Ok(checks));

    public async Task<CheckQuestions?> StartedAsync(Guid topicId, Guid sessionId, CancellationToken cancellationToken = default)
    {
        LookedFor.Add((topicId, sessionId));
        if (BegunGate is not null)
        {
            await BegunGate.Task;
        }

        return Begun;
    }

    public async Task<CallOutcome<CheckQuestions>> StartAsync(Guid topicId, Guid? sessionId, CancellationToken cancellationToken = default)
    {
        Started.Add((topicId, sessionId));
        var next = starts.Count > 1 ? starts.Dequeue() : starts.Count == 1 ? starts.Peek() : CallOutcome<CheckQuestions>.Failed();
        if (Gate is not null)
        {
            await Gate.Task;
        }

        return next;
    }
}