using Edvaniq.BuildingBlocks.Application;
using Edvaniq.Services.Content.Contracts;

namespace Edvaniq.Services.Flashcards.Application;

// Generated cards go with their document, cards the user wrote stay (docs/decisions/deletion.md).
public sealed class DocumentDeletedHandler(IGeneratedCards cards, TimeProvider time) : IIntegrationEventHandler<DocumentDeleted>
{
    public Task HandleAsync(DocumentDeleted integrationEvent, CancellationToken cancellationToken) =>
        cards.RemoveDocumentAsync(integrationEvent.UserId, integrationEvent.DocumentId, time.GetUtcNow().UtcDateTime, cancellationToken);
}