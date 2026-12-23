using Edvaniq.BuildingBlocks.Application;
using Edvaniq.Services.Flashcards.Contracts;
using Edvaniq.Services.LearningEngine.Domain;

namespace Edvaniq.Services.LearningEngine.Application;

// Same as QuestionFlaggedHandler, but Flashcards sends its own event type
public sealed class CardFlaggedHandler(IFlaggedItems items) : IIntegrationEventHandler<ItemFlagged>
{
    public async Task HandleAsync(ItemFlagged integrationEvent, CancellationToken cancellationToken)
    {
        if (!await items.ExistsAsync(integrationEvent.UserId, integrationEvent.ItemId, cancellationToken))
        {
            items.Add(FlaggedItem.Create(
                integrationEvent.UserId, integrationEvent.ItemId, integrationEvent.TopicId, integrationEvent.FlaggedAt));
        }
    }
}