namespace Edvaniq.Services.Planning.Domain;

// Due counts the new ones too, a new card was never rated
public sealed record DueCardsOfTopic(Guid TopicId, int Due, int New);

// NewCardsLeft holds for all topics and the whole study day
public sealed record DueCards(IReadOnlyList<DueCardsOfTopic> Topics, int NewCardsLeft)
{
    public static readonly DueCards None = new([], 0);
}

// the cards a review of the given topics may take today
public sealed record ReviewCards(int Count, IReadOnlyList<Guid> TopicIds)
{
    // new cards only on introduced topics, without LearningEngine (null) that's none
    public static ReviewCards Of(DueCards due, IEnumerable<Guid> topicIds, IReadOnlyDictionary<Guid, TopicStanding>? standings)
    {
        ArgumentNullException.ThrowIfNull(due);
        ArgumentNullException.ThrowIfNull(topicIds);

        var asked = topicIds.ToHashSet();
        var topics = due.Topics
            .Where(topic => asked.Contains(topic.TopicId))
            .Select(topic => (
                topic.TopicId,
                Rated: topic.Due - topic.New,
                New: due.NewCardsLeft > 0 && standings is not null && !TodayPlanner.IsNew(topic.TopicId, standings) ? topic.New : 0))
            .Where(topic => topic.Rated + topic.New > 0)
            .OrderByDescending(topic => topic.Rated)
            .ThenBy(topic => topic.TopicId)
            .ToList();
        return new(
            topics.Sum(topic => topic.Rated) + Math.Min(due.NewCardsLeft, topics.Sum(topic => topic.New)),
            [.. topics.Select(topic => topic.TopicId)]);
    }
}