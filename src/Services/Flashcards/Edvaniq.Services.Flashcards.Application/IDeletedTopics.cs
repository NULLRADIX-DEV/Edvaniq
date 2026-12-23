namespace Edvaniq.Services.Flashcards.Application;

// Topics deleted for good. Consumers have no current user, so the owner is always named.
public interface IDeletedTopics
{
    // Makes a deletion at the same time wait until the caller has saved.
    Task<bool> IsDeletedAsync(string ownerId, Guid topicId, CancellationToken cancellationToken);

    Task<IReadOnlySet<Guid>> AmongAsync(string ownerId, IReadOnlyCollection<Guid> topicIds, CancellationToken cancellationToken);

    // Notes the topic and removes its cards, the user's own only on request. The consumer saves it.
    Task DeleteAsync(string ownerId, Guid topicId, bool ownCards, DateTime deletedAt, CancellationToken cancellationToken);
}