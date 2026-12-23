using Edvaniq.Services.Flashcards.Domain;

namespace Edvaniq.Services.Flashcards.Application;

// For consumers, they have no current user and name the owner themselves.
public interface IGeneratedCards
{
    // Which of these ids are stored already or were deleted by the team, whoever they belong to.
    Task<IReadOnlySet<Guid>> KnownAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken);

    void Add(Card card);

    Task<bool> IsDocumentDeletedAsync(string ownerId, Guid documentId, CancellationToken cancellationToken);

    // Notes the document as deleted and removes its generated cards. The consumer saves it.
    Task RemoveDocumentAsync(string ownerId, Guid documentId, DateTime deletedAt, CancellationToken cancellationToken);
}