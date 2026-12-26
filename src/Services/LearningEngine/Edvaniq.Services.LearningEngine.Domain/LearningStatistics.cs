namespace Edvaniq.Services.LearningEngine.Domain;

public sealed record RankedTopic(Guid TopicId, int Mastery, TopicState State);

// A52 and A53 over all topics shown, as far back as learning records are kept
public sealed record LearningStatistics(
    int AnsweredQuestions, int? AccuracyPercent, IReadOnlyList<RankedTopic> Strongest, IReadOnlyList<RankedTopic> Weakest)
{
    public const int TopicsPerList = 3;

    public static LearningStatistics Of(
        IEnumerable<(Guid TopicId, TopicStanding Standing, IEnumerable<LearningRecord> Records)> topics,
        IReadOnlyDictionary<Guid, DateTime>? excludedUntil = null)
    {
        ArgumentNullException.ThrowIfNull(topics);
        var all = topics.ToList();
        var answers = all.SelectMany(topic => TopicStates.Kept(topic.Records, excludedUntil)).Where(record => !record.IsCard).ToList();

        // A new topic only stands at its start value
        var ranked = all.Where(topic => topic.Standing.State != TopicState.New)
            .Select(topic => new RankedTopic(topic.TopicId, topic.Standing.Mastery, topic.Standing.State))
            .ToList();
        return new LearningStatistics(
            answers.Count,
            answers.Count == 0
                ? null
                : (int)Math.Round(100m * answers.Count(answer => answer.Correct) / answers.Count, MidpointRounding.AwayFromZero),
            [.. ranked.OrderByDescending(topic => topic.Mastery).ThenBy(topic => topic.TopicId).Take(TopicsPerList)],
            [.. ranked.OrderBy(topic => topic.Mastery).ThenBy(topic => topic.TopicId).Take(TopicsPerList)]);
    }
}