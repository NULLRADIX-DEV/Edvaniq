namespace Edvaniq.Services.LearningEngine.Application;

// The deleted topics of all users, the handlers run without a current user
public interface IDeletedTopics
{
    // Those of the given topics that are deleted
    Task<IReadOnlySet<Guid>> DeletedAsync(string ownerId, IReadOnlyCollection<Guid> topicIds, CancellationToken cancellationToken);

    // Removes everything stored for the topics and remembers them, returns the number of rows
    Task<int> RemoveAsync(string ownerId, IReadOnlyCollection<Guid> topicIds, CancellationToken cancellationToken);

    // The topic of the item's newest answer outside deleted topics
    Task<Guid?> RemainingTopicAsync(string ownerId, Guid itemId, CancellationToken cancellationToken);
}