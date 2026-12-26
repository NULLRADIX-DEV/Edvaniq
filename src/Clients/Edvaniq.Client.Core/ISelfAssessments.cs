namespace Edvaniq.Client.Core;

// #548: how the user rates their own topics before the first answer.
public interface ISelfAssessments
{
    // Every visible topic of the goal LearningEngine knows, rated or not.
    Task<CallOutcome<IReadOnlyList<TopicRating>>> ListAsync(Guid learningGoalId, CancellationToken cancellationToken = default);

    // Topics left out keep their rating. At most SelfAssessmentValues.MaxTopics at once.
    Task<CallOutcome<SavedRatings>> SaveAsync(IReadOnlyDictionary<Guid, int> ratings, CancellationToken cancellationToken = default);
}

// Locked from the first answer on, the rating stays as it was or missing.
public sealed record TopicRating(Guid TopicId, int? Rating, bool Locked);

// Unknown to LearningEngine means gone, or too new.
public sealed record SavedRatings(IReadOnlyList<TopicRating> Topics, IReadOnlyList<Guid> Unknown);

// The limits of LearningEngine, the client can't reference it.
public static class SelfAssessmentValues
{
    public const int Lowest = 1;

    public const int Highest = 5;

    public const int MaxTopics = 100;
}