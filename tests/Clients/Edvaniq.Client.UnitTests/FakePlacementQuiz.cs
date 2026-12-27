using Edvaniq.Client.Core;

namespace Edvaniq.Client.UnitTests;

// Each queue answers in order, its last answer stays. Remembers every call.
internal sealed class FakePlacementQuiz : IPlacementQuiz
{
    public Queue<CallOutcome<PlacementQuiz>> Found { get; } = new();

    public Queue<CallOutcome<PlacementQuiz>> Starts { get; } = new();

    public Queue<CallOutcome<PlacementQuiz>> Finishes { get; } = new();

    // Saves everything unless the test queued something else.
    public Queue<CallOutcome<bool>> Answers { get; } = new();

    public List<string> Calls { get; } = [];

    public List<(Guid Question, IReadOnlyList<int> Chosen, int Ms)> Sent { get; } = [];

    // While set, every look waits until the test opens it.
    public TaskCompletionSource? FindGate { get; set; }

    // While set, the end waits until the test opens it.
    public TaskCompletionSource? FinishGate { get; set; }

    public async Task<CallOutcome<PlacementQuiz>> FindAsync(Guid learningGoalId, CancellationToken cancellationToken = default)
    {
        Calls.Add("find");
        if (FindGate is { } gate)
        {
            await gate.Task.WaitAsync(cancellationToken);
        }

        return Next(Found);
    }

    public Task<CallOutcome<PlacementQuiz>> StartAsync(Guid learningGoalId, CancellationToken cancellationToken = default)
    {
        Calls.Add("start");
        return Task.FromResult(Next(Starts));
    }

    public Task<CallOutcome<bool>> AnswerAsync(
        PlacementQuestion question, IReadOnlyList<int> chosen, int responseTimeMs, CancellationToken cancellationToken = default)
    {
        Calls.Add("answer");
        Sent.Add((question.Id, chosen, responseTimeMs));
        return Task.FromResult(Answers.TryDequeue(out var answer) ? answer : CallOutcome<bool>.Ok(true));
    }

    public async Task<CallOutcome<PlacementQuiz>> FinishAsync(Guid learningGoalId, CancellationToken cancellationToken = default)
    {
        Calls.Add("finish");
        if (FinishGate is { } gate)
        {
            await gate.Task.WaitAsync(cancellationToken);
        }

        return Next(Finishes);
    }

    private static CallOutcome<PlacementQuiz> Next(Queue<CallOutcome<PlacementQuiz>> queue) => queue.Count switch
    {
        0 => CallOutcome<PlacementQuiz>.Failed(),
        1 => queue.Peek(),
        _ => queue.Dequeue(),
    };
}