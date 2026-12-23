using Edvaniq.BuildingBlocks.Application;
using Edvaniq.Services.Assessment.Contracts;
using Edvaniq.Services.LearningEngine.Domain;

namespace Edvaniq.Services.LearningEngine.Application;

// The class name ends up in the consumer name, hence one handler per event
public sealed class QuestionFlaggedHandler(IFlaggedItems items) : IIntegrationEventHandler<ItemFlagged>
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