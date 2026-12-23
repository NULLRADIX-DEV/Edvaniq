using Edvaniq.BuildingBlocks.Application;
using Edvaniq.BuildingBlocks.Infrastructure;
using Edvaniq.BuildingBlocks.Infrastructure.Deletions;
using Edvaniq.Services.Content.Contracts;
using Edvaniq.Services.Knowledge.Application;

using Microsoft.EntityFrameworkCore;

namespace Edvaniq.Services.Knowledge.Infrastructure;

internal sealed class DocumentReplay(KnowledgeDbContext db, DocumentDeletedHandler handler) : DeletionReplay(db)
{
    protected override bool NeedsChoice => true;

    protected override IEnumerable<RememberedDeletion> Remembered() =>
        db.DeletedDocuments.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .Select(document => new RememberedDeletion(document.OwnerId, document.DocumentId, document.DeletedAt, document.DeleteOwnCards))
            .ToList();

    protected override IEnumerable<RestoredRow> Find(IReadOnlyCollection<Guid> ids) =>
    [
        .. db.TopicSections.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .Where(section => ids.Contains(section.DocumentId))
            .Select(section => new { section.OwnerId, Id = section.DocumentId })
            .Distinct()
            .AsEnumerable()
            .Select(row => new RestoredRow(row.OwnerId, row.Id)),
        .. db.KeyTerms.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .Where(term => ids.Contains(term.DocumentId))
            .Select(term => new { term.OwnerId, Id = term.DocumentId })
            .Distinct()
            .AsEnumerable()
            .Select(row => new RestoredRow(row.OwnerId, row.Id)),
        .. db.Topics.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .Where(topic => topic.DocumentId != null && ids.Contains(topic.DocumentId.Value))
            .Select(topic => new { topic.OwnerId, Id = topic.DocumentId!.Value })
            .Distinct()
            .AsEnumerable()
            .Select(row => new RestoredRow(row.OwnerId, row.Id)),
    ];

    protected override Task DeleteAsync(string ownerId, Guid id, DeletionEntry entry, CancellationToken cancellationToken) =>
        handler.HandleAsync(new DocumentDeleted(ownerId, id, DeleteOwnCards: entry.Choice), cancellationToken);
}