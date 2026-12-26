using Edvaniq.Client.Core;

namespace Edvaniq.Client.UnitTests;

// Answers each kind of call with its queue in order and repeats the last answer after that. Remembers what it was sent.
internal sealed class FakeLearningGoals : ILearningGoals
{
    private readonly Queue<CallOutcome<IReadOnlyList<LearningGoalInfo>>> lists = new();
    private readonly Queue<CallOutcome<LearningGoalInfo>> creates = new();

    public List<NewLearningGoal> Created { get; } = [];

    // One goal: the answers to loading it and to changing it.
    public Queue<CallOutcome<LearningGoalInfo>> Loads { get; } = new();

    public Queue<CallOutcome<LearningGoalInfo>> Changes { get; } = new();

    public List<(Guid Id, EditedLearningGoal Goal)> Changed { get; } = [];

    public Queue<CallOutcome<LearningGoalInfo>> Completions { get; } = new();

    public List<Guid> Completed { get; } = [];

    // Set, a change waits for it.
    public TaskCompletionSource? HoldChange { get; set; }

    // Set, the list comes from it.
    public Task<CallOutcome<IReadOnlyList<LearningGoalInfo>>>? HoldList { get; set; }

    public int ListCalls { get; private set; }

    public bool HasLists => lists.Count > 0;

    // A user who already has a goal, the plan follows it.
    public static FakeLearningGoals WithOne() => new FakeLearningGoals().List(new LearningGoalInfo(
        Guid.NewGuid(), LearningGoalValues.FreeLearning, "Biologie", null, null, null, "de", null, DateTime.UnixEpoch, InPlan: true));

    public FakeLearningGoals List(params LearningGoalInfo[] goals) => List(CallOutcome<IReadOnlyList<LearningGoalInfo>>.Ok(goals));

    public FakeLearningGoals List(CallOutcome<IReadOnlyList<LearningGoalInfo>> outcome)
    {
        lists.Enqueue(outcome);
        return this;
    }

    public FakeLearningGoals Create(CallOutcome<LearningGoalInfo> outcome)
    {
        creates.Enqueue(outcome);
        return this;
    }

    public Task<CallOutcome<IReadOnlyList<LearningGoalInfo>>> ListAsync(CancellationToken cancellationToken = default)
    {
        ListCalls++;
        return HoldList ?? Task.FromResult(Next(lists, CallOutcome<IReadOnlyList<LearningGoalInfo>>.Ok([])));
    }

    // A goal made of what was sent, unless the test queued an answer.
    public Task<CallOutcome<LearningGoalInfo>> CreateAsync(NewLearningGoal goal, CancellationToken cancellationToken = default)
    {
        Created.Add(goal);
        var made = new LearningGoalInfo(
            Guid.NewGuid(),
            goal.Kind,
            goal.Name,
            goal.ExamType,
            goal.ExamDate is null ? null : DateOnly.Parse(goal.ExamDate, System.Globalization.CultureInfo.InvariantCulture),
            goal.Level,
            goal.OutputLanguage,
            goal.Goal,
            DateTime.UnixEpoch,
            InPlan: Created.Count == 1);
        return Task.FromResult(Next(creates, CallOutcome<LearningGoalInfo>.Ok(made)));
    }

    public Task<CallOutcome<LearningGoalInfo>> GetAsync(Guid id, CancellationToken cancellationToken = default) =>
        Task.FromResult(Next(Loads, new CallOutcome<LearningGoalInfo>(CallResult.NotFound)));

    public async Task<CallOutcome<LearningGoalInfo>> ChangeAsync(Guid id, EditedLearningGoal goal, CancellationToken cancellationToken = default)
    {
        Changed.Add((id, goal));
        if (HoldChange is { } hold)
        {
            await hold.Task;
        }

        return Next(Changes, CallOutcome<LearningGoalInfo>.Failed());
    }

    public async Task<CallOutcome<LearningGoalInfo>> CompleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        Completed.Add(id);
        if (HoldChange is { } hold)
        {
            await hold.Task;
        }

        return Next(Completions, CallOutcome<LearningGoalInfo>.Failed());
    }

    // A deleted goal leaves the list, unless the test queued another answer.
    public Queue<CallOutcome<bool>> Deletions { get; } = new();

    public List<(Guid Id, bool? DeleteOwnCards)> Deleted { get; } = [];

    // Set, a deletion waits for it.
    public TaskCompletionSource? HoldDeletion { get; set; }

    public async Task<CallOutcome<bool>> DeleteAsync(Guid id, bool? deleteOwnCards = null, CancellationToken cancellationToken = default)
    {
        Deleted.Add((id, deleteOwnCards));
        if (HoldDeletion is { } hold)
        {
            await hold.Task;
        }

        if (Deletions.Count > 0)
        {
            return Deletions.Dequeue();
        }

        if (lists.TryDequeue(out var last))
        {
            List([.. last.Value!.Where(goal => goal.Id != id)]);
        }

        return CallOutcome<bool>.Ok(true);
    }

    private static T Next<T>(Queue<T> queue, T otherwise) =>
        queue.Count > 1 ? queue.Dequeue() : queue.Count == 1 ? queue.Peek() : otherwise;
}