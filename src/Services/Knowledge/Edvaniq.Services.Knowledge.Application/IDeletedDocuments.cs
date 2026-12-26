using Edvaniq.Services.Knowledge.Domain;

namespace Edvaniq.Services.Knowledge.Application;

// Content's deleted documents. Consumers have no current user, so every query names the owner.
public interface IDeletedDocuments
{
    Task<bool> IsDeletedAsync(string ownerId, Guid documentId, CancellationToken cancellationToken);

    // Notes the document as deleted and removes its sections and the topics that go with them (DocumentRemoval). Returns
    // the removed topics, none if the document was deleted before. Only changes the context, the consumer saves it.
    Task<IReadOnlyList<Topic>> RemoveAsync(
        string ownerId, Guid documentId, bool? deleteOwnCards, DateTime deletedAt, CancellationToken cancellationToken);

    // The topics RemoveAsync would take right now. Changes nothing.
    Task<IReadOnlyList<RemovedTopic>> PreviewAsync(string ownerId, Guid documentId, CancellationToken cancellationToken);
}

// Hidden also for a subtopic of a hidden topic.
public sealed record RemovedTopic(Guid Id, Guid? ParentId, string Name, bool Hidden);