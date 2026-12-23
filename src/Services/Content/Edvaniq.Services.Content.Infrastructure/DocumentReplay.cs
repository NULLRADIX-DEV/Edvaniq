using Edvaniq.BuildingBlocks.Application;
using Edvaniq.BuildingBlocks.Infrastructure;
using Edvaniq.BuildingBlocks.Infrastructure.Deletions;

using Microsoft.EntityFrameworkCore;

namespace Edvaniq.Services.Content.Infrastructure;

// Content keeps no note of its own, the list has them from the receivers.
internal sealed class DocumentReplay(ContentDbContext db, DocumentDeletion documents) : DeletionReplay(db)
{
    protected override bool NeedsChoice => true;

    protected override IEnumerable<RememberedDeletion> Remembered() => [];

    protected override IEnumerable<RestoredRow> Find(IReadOnlyCollection<Guid> ids) =>
        db.Documents.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .Where(document => ids.Contains(document.Id))
            .Select(document => new RestoredRow(document.OwnerId, document.Id))
            .ToList();

    protected override Task DeleteAsync(string ownerId, Guid id, DeletionEntry entry, CancellationToken cancellationToken) =>
        documents.DeleteAsync(ownerId, id, entry.Choice, cancellationToken);
}