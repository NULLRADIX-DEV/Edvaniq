using Edvaniq.Client.Core;

namespace Edvaniq.Client.UnitTests;

// Answers in order, then repeats the last one. Without any, nobody learned yet.
internal sealed class FakeHomeStatistics : IHomeStatistics
{
    private readonly Queue<CallOutcome<HomeStatistics>> answers = new();

    public int Calls { get; private set; }

    // Holds every call back until set
    public TaskCompletionSource? Gate { get; set; }

    public FakeHomeStatistics Answer(StudyTime? time, LearningNumbers? learning) =>
        Answer(CallOutcome<HomeStatistics>.Ok(new HomeStatistics(time, learning)));

    public FakeHomeStatistics Answer(CallOutcome<HomeStatistics> outcome)
    {
        answers.Enqueue(outcome);
        return this;
    }

    public async Task<CallOutcome<HomeStatistics>> GetAsync(CancellationToken cancellationToken = default)
    {
        Calls++;
        var next = answers.Count > 1
            ? answers.Dequeue()
            : answers.Count == 1 ? answers.Peek() : CallOutcome<HomeStatistics>.Ok(new HomeStatistics(new StudyTime(0, 0), new LearningNumbers(0, null, [], [])));
        if (Gate is not null)
        {
            await Gate.Task;
        }

        return next;
    }
}