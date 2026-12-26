using Edvaniq.Client.Core;

namespace Edvaniq.Client.UnitTests;

// One session as Planning keeps it, queued answers come once in order, every call is remembered
internal sealed class FakeSessions(SessionInfo session) : ISessions
{
    private readonly Dictionary<string, Queue<CallOutcome<SessionInfo>>> answers = [];

    public SessionInfo Session { get; private set; } = session;

    public List<string> Calls { get; } = [];

    // #399: apart from Calls, the signals come beside them
    public List<Guid> Activity { get; } = [];

    public Func<Guid, CancellationToken, Task>? OnActivity { get; set; }

    // While set, every call waits until the test opens it, or only the one named in GatedCall.
    public TaskCompletionSource? Gate { get; set; }

    public string? GatedCall { get; set; }

    // That many calls pass the gate first
    public int FreeCalls { get; set; }

    public static SessionInfo Of(params SessionStep[] steps) => new(
        Guid.Parse("3a4b5c6d-7e8f-4a9b-8c0d-1e2f3a4b5c63"),
        Guid.Parse("2e3f4a5b-6c7d-4e8f-9a0b-1c2d3e4f5a62"),
        Guid.Parse("5f0c4a3e-1b2d-4c5e-8f9a-0b1c2d3e4f50"),
        Existing: false,
        steps,
        CurrentStep: 0,
        SessionOutcome.Running,
        Bonus: false);

    // "start", "bonus", "get", "advance", "complete" or "abort".
    public FakeSessions Answer(string call, CallOutcome<SessionInfo> outcome)
    {
        if (!answers.TryGetValue(call, out var queue))
        {
            answers[call] = queue = new();
        }

        queue.Enqueue(outcome);
        return this;
    }

    public Task<CallOutcome<SessionInfo>> StartAsync(Guid blockId, CancellationToken cancellationToken = default) =>
        AnswerAsync("start", $"start {blockId:D}", () => Session);

    public Task<CallOutcome<SessionInfo>> StartBonusAsync(CancellationToken cancellationToken = default) =>
        AnswerAsync("bonus", "bonus", () => Session);

    public Task<CallOutcome<SessionInfo>> GetAsync(Guid sessionId, CancellationToken cancellationToken = default) =>
        AnswerAsync("get", "get", () => Session);

    public Task<CallOutcome<SessionInfo>> AdvanceAsync(Guid sessionId, int step, CancellationToken cancellationToken = default) =>
        AnswerAsync("advance", $"advance {step}", () => Session with { CurrentStep = Math.Max(Session.CurrentStep, step), Existing = true });

    public Task<CallOutcome<SessionInfo>> CompleteAsync(Guid sessionId, CancellationToken cancellationToken = default) =>
        AnswerAsync("complete", "complete", () => Session.Running ? Session with { Outcome = SessionOutcome.Completed } : Session);

    public Task<CallOutcome<SessionInfo>> AbortAsync(Guid sessionId, CancellationToken cancellationToken = default) =>
        AnswerAsync("abort", "abort", () => Session.Running ? Session with { Outcome = SessionOutcome.Aborted } : Session);

    public Task<CallOutcome<SessionInfo>> RenewReviewAsync(Guid sessionId, CancellationToken cancellationToken = default) =>
        AnswerAsync("review", "review", () => Session);

    public Task ReportActivityAsync(Guid sessionId, CancellationToken cancellationToken = default)
    {
        Activity.Add(sessionId);
        return OnActivity?.Invoke(sessionId, cancellationToken) ?? Task.CompletedTask;
    }

    private async Task<CallOutcome<SessionInfo>> AnswerAsync(string call, string record, Func<SessionInfo> change)
    {
        Calls.Add(record);
        if (Gate is not null && Calls.Count > FreeCalls && (GatedCall is null || GatedCall == call))
        {
            await Gate.Task;
        }

        if (answers.TryGetValue(call, out var queue) && queue.Count > 0)
        {
            return queue.Dequeue();
        }

        Session = change();
        return CallOutcome<SessionInfo>.Ok(Session);
    }
}