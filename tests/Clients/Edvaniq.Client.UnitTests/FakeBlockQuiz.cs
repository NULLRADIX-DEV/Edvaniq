using Edvaniq.Client.Core;

namespace Edvaniq.Client.UnitTests;

// Answers each open with the next outcome of its queue and repeats the last. Remembers what it was asked.
internal sealed class FakeBlockQuiz : IBlockQuiz
{
    private readonly Queue<CallOutcome<BlockQuiz>> opens = new();

    public List<(Guid TopicId, Guid BlockId, int Size)> Opened { get; } = [];

    public FakeBlockQuiz Open(CallOutcome<BlockQuiz> outcome)
    {
        opens.Enqueue(outcome);
        return this;
    }

    private readonly Queue<CallOutcome<ReviewQuiz>> reviews = new();

    public List<(Guid BlockId, IReadOnlyList<Guid> QuestionIds, IReadOnlyList<ReviewRefresh> Refresh)> ReviewsOpened { get; } = [];

    public FakeBlockQuiz Review(CallOutcome<ReviewQuiz> outcome)
    {
        reviews.Enqueue(outcome);
        return this;
    }

    public Task<CallOutcome<ReviewQuiz>> OpenReviewAsync(
        Guid blockId, IReadOnlyList<Guid> questionIds, IReadOnlyList<ReviewRefresh> refresh, CancellationToken cancellationToken = default)
    {
        ReviewsOpened.Add((blockId, questionIds, refresh));
        return Task.FromResult(reviews.Count > 1 ? reviews.Dequeue() : reviews.Count == 1 ? reviews.Peek() : CallOutcome<ReviewQuiz>.Failed());
    }

    public FakeBlockQuiz Open(BlockQuiz quiz) => Open(CallOutcome<BlockQuiz>.Ok(quiz));

    public Task<CallOutcome<BlockQuiz>> OpenAsync(Guid topicId, Guid blockId, int size, CancellationToken cancellationToken = default)
    {
        Opened.Add((topicId, blockId, size));
        var next = opens.Count > 1 ? opens.Dequeue() : opens.Count == 1 ? opens.Peek() : CallOutcome<BlockQuiz>.Failed();
        return Task.FromResult(next);
    }
}