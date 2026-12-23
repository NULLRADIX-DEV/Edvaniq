using Edvaniq.Services.LearningEngine.Domain;

namespace Edvaniq.Services.LearningEngine.Application;

// Shared by both handlers, a release can arrive before its flag
public static class FlagUpdates
{
    public static async Task TakeAsync(
        this IFlaggedItems items,
        string ownerId,
        Guid itemId,
        Guid topicId,
        DateTime flaggedAt,
        DateTime? releasedAt,
        CancellationToken cancellationToken)
    {
        if (await items.FindAsync(ownerId, itemId, cancellationToken) is { } known)
        {
            known.Take(topicId, flaggedAt, releasedAt);
            return;
        }

        items.Add(FlaggedItem.Create(ownerId, itemId, topicId, flaggedAt, releasedAt));
    }
}