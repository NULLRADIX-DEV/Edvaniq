using Edvaniq.BuildingBlocks.Application;
using Edvaniq.Services.Assessment.Contracts;

namespace Edvaniq.Services.LearningEngine.Application;

// The class name ends up in the consumer name, hence one handler per event
public sealed class QuestionFlaggedHandler(IFlaggedItems items, IDeletedTopics deletedTopics) : IIntegrationEventHandler<ItemFlagged>
{
    public Task HandleAsync(ItemFlagged integrationEvent, CancellationToken cancellationToken) =>
        items.TakeAsync(
            deletedTopics,
            integrationEvent.UserId,
            integrationEvent.ItemId,
            integrationEvent.TopicId,
            integrationEvent.FlaggedAt,
            integrationEvent.ReleasedAt,
            resetAt: null,
            cancellationToken);
}