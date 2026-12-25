using Edvaniq.BuildingBlocks.Application;
using Edvaniq.BuildingBlocks.Infrastructure;
using Edvaniq.BuildingBlocks.Infrastructure.Deletions;
using Edvaniq.Services.Flashcards.Application;

using Microsoft.EntityFrameworkCore;

namespace Edvaniq.Services.Flashcards.Infrastructure;

internal sealed class DocumentReplay(FlashcardsDbContext db, IGeneratedCards cards) : DeletionReplay(db)
{
    protected override IEnumerable<RememberedDeletion> Remembered() =>
        db.DeletedDocuments.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .Select(document => new RememberedDeletion(document.OwnerId, document.DocumentId, document.DeletedAt, null))
            .ToList();

    protected override IEnumerable<RestoredRow> Find(IReadOnlyCollection<Guid> ids) =>
        db.Cards.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .Where(card => card.DocumentId != null && ids.Contains(card.DocumentId.Value))
            .Select(card => new { card.OwnerId, Id = card.DocumentId!.Value })
            .Distinct()
            .AsEnumerable()
            .Select(row => new RestoredRow(row.OwnerId, row.Id))
            .ToList();

    protected override Task DeleteAsync(string ownerId, Guid id, DeletionEntry entry, CancellationToken cancellationToken) =>
        cards.RemoveDocumentAsync(ownerId, id, entry.DeletedAt, cancellationToken);
}