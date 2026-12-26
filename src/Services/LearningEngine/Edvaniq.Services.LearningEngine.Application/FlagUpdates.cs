using Edvaniq.Services.LearningEngine.Domain;

namespace Edvaniq.Services.LearningEngine.Application;

// Shared by both handlers, a release can arrive before its flag
public static class FlagUpdates
{
    public static async Task TakeAsync(
        this IFlaggedItems items,
        IDeletedTopics deletedTopics,
        string ownerId,
        Guid itemId,
        Guid topicId,
        DateTime flaggedAt,
        DateTime? releasedAt,
        DateTime? resetAt,
        CancellationToken cancellationToken)
    {
        var known = await items.FindAsync(ownerId, itemId, cancellationToken);
        if ((await deletedTopics.DeletedAsync(ownerId, [topicId], cancellationToken)).Count > 0)
        {
            var remaining = await deletedTopics.RemainingTopicAsync(ownerId, itemId, cancellationToken) ?? known?.TopicId;
            if (remaining is null)
            {
                return;
            }

            topicId = remaining.Value;
        }

        if (known is not null)
        {
            known.Take(topicId, flaggedAt, releasedAt, resetAt);
            return;
        }

        items.Add(FlaggedItem.Create(ownerId, itemId, topicId, flaggedAt, releasedAt, resetAt));
    }
}