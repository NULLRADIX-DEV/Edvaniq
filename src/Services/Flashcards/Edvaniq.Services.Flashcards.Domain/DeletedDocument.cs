using Edvaniq.BuildingBlocks.Domain;

namespace Edvaniq.Services.Flashcards.Domain;

// Keeps late cards of a deleted document from coming back. Goes with the user.
public sealed class DeletedDocument : IOwnedByUser
{
    private DeletedDocument(string ownerId, Guid documentId, DateTime deletedAt)
    {
        OwnerId = ownerId;
        DocumentId = documentId;
        DeletedAt = deletedAt;
    }

    public Guid DocumentId { get; private set; }

    public string OwnerId { get; private set; }

    // UTC.
    public DateTime DeletedAt { get; private set; }

    public static DeletedDocument Of(string ownerId, Guid documentId, DateTime deletedAt) => new(ownerId, documentId, deletedAt);
}