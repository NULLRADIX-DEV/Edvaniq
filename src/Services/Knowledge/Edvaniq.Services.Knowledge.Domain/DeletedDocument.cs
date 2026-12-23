using Edvaniq.BuildingBlocks.Domain;

namespace Edvaniq.Services.Knowledge.Domain;

// Content's document the user deleted, only its id. DocumentAnalyzed of the same document may still be on its way and
// arrive later on another consumer, this keeps it from bringing the topics back. No state of Content, no expiry: it goes
// with the user (UserDeleted).
public sealed class DeletedDocument : IOwnedByUser
{
    private DeletedDocument(string ownerId, Guid documentId, DateTime deletedAt, bool? deleteOwnCards)
    {
        OwnerId = ownerId;
        DocumentId = documentId;
        DeletedAt = deletedAt;
        DeleteOwnCards = deleteOwnCards;
    }

    public Guid DocumentId { get; private set; }

    public string OwnerId { get; private set; }

    // UTC.
    public DateTime DeletedAt { get; private set; }

    // The user's choice, needed again after a restore. Null if nobody asked them.
    public bool? DeleteOwnCards { get; private set; }

    public static DeletedDocument Of(string ownerId, Guid documentId, DateTime deletedAt, bool? deleteOwnCards = null) =>
        new(ownerId, documentId, deletedAt, deleteOwnCards);
}