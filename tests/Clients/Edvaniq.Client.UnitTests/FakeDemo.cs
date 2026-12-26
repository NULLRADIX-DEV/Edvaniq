using Edvaniq.Client.Core;

namespace Edvaniq.Client.UnitTests;

// Answers from its queues in order, the last answer stays. No demo by default.
internal sealed class FakeDemo : IDemo
{
    public Queue<CallOutcome<DemoInfo>> Finds { get; } = new();

    public Queue<CallOutcome<DemoInfo>> Creates { get; } = new();

    // The goals a demo was asked for.
    public List<Guid> Created { get; } = [];

    // Set, creating waits for it.
    public TaskCompletionSource? Hold { get; set; }

    public Task<CallOutcome<DemoInfo>> FindAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(Next(Finds, new CallOutcome<DemoInfo>(CallResult.NotFound)));

    public async Task<CallOutcome<DemoInfo>> CreateAsync(Guid learningGoalId, CancellationToken cancellationToken = default)
    {
        Created.Add(learningGoalId);
        if (Hold is { } hold)
        {
            await hold.Task;
        }

        return Next(Creates, In(learningGoalId));
    }

    public static CallOutcome<DemoInfo> In(Guid goal, bool hasMaterial = true) => CallOutcome<DemoInfo>.Ok(new DemoInfo(goal, hasMaterial));

    private static T Next<T>(Queue<T> queue, T otherwise) =>
        queue.Count > 1 ? queue.Dequeue() : queue.Count == 1 ? queue.Peek() : otherwise;
}