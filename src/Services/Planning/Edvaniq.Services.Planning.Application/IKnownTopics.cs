using Edvaniq.Services.Planning.Domain;

namespace Edvaniq.Services.Planning.Application;

// The topics known from TopicsChanged, for its handler and the plan. A consumer has no current user, so every query
// names the owner.
public interface IKnownTopics
{
    Task<TopicsSnapshot?> SnapshotAsync(string ownerId, Guid learningGoalId, CancellationToken cancellationToken);

    // The owner's topics of this learning goal and those with one of the ids, wherever they belong now.
    Task<IReadOnlyList<KnownTopic>> ListAsync(string ownerId, Guid learningGoalId, IReadOnlyCollection<Guid> topicIds, CancellationToken cancellationToken);

    // not hidden ones of all learning goals, in the order of the material and those without a rank last
    Task<IReadOnlyList<KnownTopic>> ActiveAsync(string ownerId, CancellationToken cancellationToken);

    void Add(TopicsSnapshot snapshot);

    void Add(KnownTopic topic);

    void Remove(KnownTopic topic);

    void Remove(TopicsSnapshot snapshot);
}

public static class KnownTopicsOfSessions
{
    // #402: false once the session's topic left its goal, a hidden one is still known
    public static async Task<bool> KnowsTopicOfAsync(this IKnownTopics topics, Session session, CancellationToken cancellationToken) =>
        (await topics.ListAsync(session.OwnerId, session.LearningGoalId, [session.TopicId], cancellationToken))
            .Any(topic => topic.TopicId == session.TopicId);
}