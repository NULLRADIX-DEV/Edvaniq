using Edvaniq.Services.LearningEngine.Application;

namespace Edvaniq.Services.LearningEngine.UnitTests;

// Remembers what was removed, the rows themselves are for the integration tests
internal sealed class FakeDeletedTopics(params Guid[] deleted) : IDeletedTopics
{
    public List<(string OwnerId, Guid TopicId)> Removed { get; } = [];

    public Guid? RemainingTopic { get; init; }

    public Task<IReadOnlySet<Guid>> DeletedAsync(string ownerId, IReadOnlyCollection<Guid> topicIds, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlySet<Guid>>(deleted.Intersect(topicIds).ToHashSet());

    public Task<int> RemoveAsync(string ownerId, IReadOnlyCollection<Guid> topicIds, CancellationToken cancellationToken)
    {
        Removed.AddRange(topicIds.Select(topic => (ownerId, topic)));
        return Task.FromResult(topicIds.Count);
    }

    public Task<Guid?> RemainingTopicAsync(string ownerId, Guid itemId, CancellationToken cancellationToken) => Task.FromResult(RemainingTopic);
}