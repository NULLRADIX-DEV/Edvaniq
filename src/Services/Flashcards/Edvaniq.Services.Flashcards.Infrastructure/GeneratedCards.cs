using Edvaniq.BuildingBlocks.Infrastructure;
using Edvaniq.Services.Flashcards.Application;
using Edvaniq.Services.Flashcards.Domain;

using Microsoft.EntityFrameworkCore;

namespace Edvaniq.Services.Flashcards.Infrastructure;

// No current user here, the owner filter would throw.
internal sealed class GeneratedCards(FlashcardsDbContext db) : IGeneratedCards
{
    public async Task<IReadOnlySet<Guid>> KnownAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
    {
        var stored = await db.Cards.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .Where(card => ids.Contains(card.Id))
            .Select(card => card.Id)
            .ToListAsync(cancellationToken);
        var deleted = await db.ReportDecisions.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .Where(decision => ids.Contains(decision.ItemId) && decision.Verdict == ReportVerdict.Deleted)
            .Select(decision => decision.ItemId)
            .ToListAsync(cancellationToken);
        return stored.Concat(deleted).ToHashSet();
    }

    public void Add(Card card) => db.Cards.Add(card);

    // Locks the row or its gap to make a deletion at the same time wait for the new cards.
    public async Task<bool> IsDocumentDeletedAsync(string ownerId, Guid documentId, CancellationToken cancellationToken) =>
        (await db.DeletedDocuments
            .FromSql($"SELECT * FROM DeletedDocuments WHERE OwnerId = {ownerId} AND DocumentId = {documentId} FOR SHARE")
            .IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .AsNoTracking()
            .ToListAsync(cancellationToken)).Count > 0;

    // The lock also finds cards saved a moment ago, and the answers go with their cards
    public async Task RemoveDocumentAsync(string ownerId, Guid documentId, DateTime deletedAt, CancellationToken cancellationToken)
    {
        if (await IsDocumentDeletedAsync(ownerId, documentId, cancellationToken))
        {
            return;
        }

        db.DeletedDocuments.Add(DeletedDocument.Of(ownerId, documentId, deletedAt));
        db.Cards.RemoveRange(await db.Cards
            .FromSql($"SELECT SQL_BUFFER_RESULT * FROM Cards WHERE OwnerId = {ownerId} AND DocumentId = {documentId} FOR UPDATE")
            .IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .ToListAsync(cancellationToken));

        // After the cards, their lock makes a decision at the same time come first
        db.ReportDecisions.RemoveRange(await db.ReportDecisions
            .FromSql($"SELECT SQL_BUFFER_RESULT * FROM ReportDecisions WHERE OwnerId = {ownerId} AND DocumentId = {documentId} FOR UPDATE")
            .IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .ToListAsync(cancellationToken));
    }
}