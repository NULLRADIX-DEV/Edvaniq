using Edvaniq.BuildingBlocks.Application;
using Edvaniq.Services.Flashcards.Contracts;

namespace Edvaniq.Services.LearningEngine.Application;

// Same as QuestionFlaggedHandler, but Flashcards sends its own event type
public sealed class CardFlaggedHandler(IFlaggedItems items, IDeletedTopics deletedTopics) : IIntegrationEventHandler<ItemFlagged>
{
    public Task HandleAsync(ItemFlagged integrationEvent, CancellationToken cancellationToken) =>
        items.TakeAsync(
            deletedTopics,
            integrationEvent.UserId,
            integrationEvent.ItemId,
            integrationEvent.TopicId,
            integrationEvent.FlaggedAt,
            integrationEvent.ReleasedAt,
            integrationEvent.ResetAt,
            cancellationToken);
}