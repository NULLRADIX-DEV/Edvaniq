using Edvaniq.BuildingBlocks.Application;
using Edvaniq.Services.Assessment.Contracts;

namespace Edvaniq.Services.LearningEngine.Application;

// The class name ends up in the consumer name, hence one handler per event
public sealed class QuestionFlaggedHandler(IFlaggedItems items) : IIntegrationEventHandler<ItemFlagged>
{
    public Task HandleAsync(ItemFlagged integrationEvent, CancellationToken cancellationToken) =>
        items.TakeAsync(
            integrationEvent.UserId,
            integrationEvent.ItemId,
            integrationEvent.TopicId,
            integrationEvent.FlaggedAt,
            integrationEvent.ReleasedAt,
            cancellationToken);
}