using Edvaniq.Client.Core;

namespace Edvaniq.Client.UnitTests;

// Answers with its queue in order, every card after that is new
internal sealed class FakeCards : ICards
{
    private readonly Queue<CallOutcome<SavedCard>> answers = new();

    public List<Guid> Saved { get; } = [];

    // Held back until set
    public TaskCompletionSource? Gate { get; init; }

    public CancellationToken LastToken { get; private set; }

    public FakeCards Answer(CallOutcome<SavedCard> outcome)
    {
        answers.Enqueue(outcome);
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
}