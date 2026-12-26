using Edvaniq.Services.Assessment.Domain;

namespace Edvaniq.Services.Assessment.Application;

// The topics known from TopicsChanged, for its handler. A consumer has no current user, so every query names the owner.
public interface IKnownTopics
{
    Task<TopicsSnapshot?> SnapshotAsync(string ownerId, Guid learningGoalId, CancellationToken cancellationToken);

    Task<bool> IsKnownAsync(string ownerId, Guid topicId, CancellationToken cancellationToken);

    // The owner's topics of this learning goal and those with one of the ids, wherever they belong now.
    Task<IReadOnlyList<KnownTopic>> ListAsync(string ownerId, Guid learningGoalId, IReadOnlyCollection<Guid> topicIds, CancellationToken cancellationToken);

    void Add(TopicsSnapshot snapshot);

    void Add(KnownTopic topic);

    // Forgets a topic missing from a newer state. Its questions stay unasked, it may have moved.
    void Remove(KnownTopic topic);

    // Topics Knowledge deleted for good (#542), with their questions, attempts and block quizzes.
    Task DeleteAsync(string ownerId, IReadOnlyCollection<Guid> topicIds, CancellationToken cancellationToken);

    // The short test of a goal, also a finished one
    Task DeletePlacementAsync(string ownerId, Guid learningGoalId, CancellationToken cancellationToken);
}