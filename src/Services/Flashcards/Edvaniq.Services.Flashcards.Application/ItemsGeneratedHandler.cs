using Edvaniq.BuildingBlocks.Application;
using Edvaniq.Services.Content.Contracts;
using Edvaniq.Services.Flashcards.Domain;

using Microsoft.Extensions.Logging;

namespace Edvaniq.Services.Flashcards.Application;

// Doesn't wait for the topic, its cards pause until TopicsChanged names it.
public sealed partial class ItemsGeneratedHandler(
    IGeneratedCards cards, IDeletedTopics deletedTopics, TimeProvider time, ILogger<ItemsGeneratedHandler> logger)
    : IIntegrationEventHandler<ItemsGenerated>
{
    public async Task HandleAsync(ItemsGenerated integrationEvent, CancellationToken cancellationToken)
    {
        var (owner, document) = (integrationEvent.UserId, integrationEvent.DocumentId);
        var items = integrationEvent.Items.Where(item => item.Kind == ItemKind.Card).DistinctBy(item => item.ItemId).ToList();
        if (items.Count == 0)
        {
            return;
        }

        if (integrationEvent.TopicId is not { } topicId)
        {
            LogWithoutTopic(document);
            return;
        }

        // The deletions have their own consumers and may have been first.
        if (await cards.IsDocumentDeletedAsync(owner, document, cancellationToken)
            || await deletedTopics.IsDeletedAsync(owner, topicId, cancellationToken))
        {
            return;
        }

        var known = await cards.KnownAsync([.. items.Select(item => item.ItemId)], cancellationToken);
        var now = time.GetUtcNow().UtcDateTime;
        foreach (var item in items.Where(item => !known.Contains(item.ItemId)))
        {
            if (item.Card is not { } card || !Card.IsValid(card.Front, card.Back, item.ModelId, item.PromptVersion))
            {
                LogInvalidItem(item.ItemId, document);
                continue;
            }

            var source = new CardSource(document, item.SectionId, item.ModelId, item.PromptVersion);
            cards.Add(Card.CreateGenerated(item.ItemId, owner, topicId, card.Front, card.Back, source, now));
        }
    }

    // Ids only, never the text of a card.
    [LoggerMessage(Level = LogLevel.Warning, Message = "Item {ItemId} of document {DocumentId} is no valid card and was left out")]
    private partial void LogInvalidItem(Guid itemId, Guid documentId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Cards of document {DocumentId} name no topic and were dropped")]
    private partial void LogWithoutTopic(Guid documentId);
}