using Edvaniq.Client.Core;

namespace Edvaniq.Client.UnitTests;

// Saves everything unless the test queued an answer, and remembers what it was sent.
internal sealed class FakeSelfAssessments : ISelfAssessments
{
    public CallOutcome<IReadOnlyList<TopicRating>> Ratings { get; set; } = CallOutcome<IReadOnlyList<TopicRating>>.Ok([]);

    public Queue<CallOutcome<SavedRatings>> Answers { get; } = new();

    public List<IReadOnlyDictionary<Guid, int>> Sent { get; } = [];

    public int ListCalls { get; private set; }

    public FakeSelfAssessments With(params TopicRating[] ratings)
    {
        Ratings = CallOutcome<IReadOnlyList<TopicRating>>.Ok(ratings);
        return this;
    }

    public Task<CallOutcome<IReadOnlyList<TopicRating>>> ListAsync(Guid learningGoalId, CancellationToken cancellationToken = default)
    {
        ListCalls++;
        return Task.FromResult(Ratings);
    }

    public Task<CallOutcome<SavedRatings>> SaveAsync(IReadOnlyDictionary<Guid, int> ratings, CancellationToken cancellationToken = default)
    {
        Sent.Add(ratings);
        return Task.FromResult(Answers.TryDequeue(out var answer)
            ? answer
            : CallOutcome<SavedRatings>.Ok(new([.. ratings.Select(rating => new TopicRating(rating.Key, rating.Value, false))], [])));
    }
}