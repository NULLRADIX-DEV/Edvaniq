using Edvaniq.BuildingBlocks.Application;
using Edvaniq.BuildingBlocks.Infrastructure;
using Edvaniq.BuildingBlocks.Infrastructure.Deletions;
using Edvaniq.Services.Assessment.Application;

using Microsoft.EntityFrameworkCore;

namespace Edvaniq.Services.Assessment.Infrastructure;

internal sealed class DocumentReplay(AssessmentDbContext db, IDeletedDocuments documents) : DeletionReplay(db)
{
    protected override IEnumerable<RememberedDeletion> Remembered() =>
        db.DeletedDocuments.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .Select(document => new RememberedDeletion(document.OwnerId, document.DocumentId, document.DeletedAt, null))
            .ToList();

    protected override IEnumerable<RestoredRow> Find(IReadOnlyCollection<Guid> ids) =>
        db.Questions.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .Where(question => ids.Contains(question.DocumentId))
            .Select(question => new { question.OwnerId, Id = question.DocumentId })
            .Distinct()
            .AsEnumerable()
            .Select(row => new RestoredRow(row.OwnerId, row.Id))
            .ToList();

    protected override Task DeleteAsync(string ownerId, Guid id, DeletionEntry entry, CancellationToken cancellationToken) =>
        documents.RemoveAsync(ownerId, id, entry.DeletedAt, cancellationToken);
}