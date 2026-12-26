using Edvaniq.BuildingBlocks.Application;
using Edvaniq.BuildingBlocks.Infrastructure;
using Edvaniq.Services.Content.Contracts;
using Edvaniq.Services.Content.Domain;
using Edvaniq.Services.Content.Infrastructure.Files;

using Microsoft.EntityFrameworkCore;

namespace Edvaniq.Services.Content.Infrastructure;

// The one way a single document goes, by its user or with its learning goal.
// A goal goes without a user logged in, so every query names the owner.
internal sealed class DocumentDeletion(ContentDbContext db, StoredFiles files, IEventOutbox outbox)
{
    // The file goes first. A retry after a worker's save or a failure still finds the document.
    public async Task<bool> DeleteAsync(string ownerId, Guid id, bool? deleteOwnCards, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            var document = await db.Documents.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
                .FirstOrDefaultAsync(item => item.OwnerId == ownerId && item.Id == id, cancellationToken);
            if (document is null)
            {
                return false;
            }

            if (document.FileId is { } fileId)
            {
                await files.DeleteAsync(ownerId, fileId, cancellationToken);
            }

            await HandOverPoolsAsync(document, cancellationToken);
            db.Documents.Remove(document);

            // #344: a summary resting on it goes too, the next request makes a new one
            db.TopicSummaries.RemoveRange(await db.TopicSummaries.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
                .Where(summary => summary.OwnerId == ownerId && summary.Sections.Any(section => section.DocumentId == id))
                .ToListAsync(cancellationToken));
            db.CardRequests.RemoveRange(await db.CardRequests.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
                .Where(request => request.OwnerId == ownerId && request.Sections.Any(section => section.DocumentId == id))
                .ToListAsync(cancellationToken));
            outbox.Add(new DocumentDeleted(document.OwnerId, document.Id, document.LearningGoalId, deleteOwnCards));
            try
            {
                await db.SaveChangesAsync(cancellationToken);
                return true;
            }
            // #531: also a deadlock with a deletion handing a pool over.
            catch (DbUpdateException) when (attempt < MaxDeleteAttempts)
            {
                db.ChangeTracker.Clear();
            }
        }
    }

    // #531: the pool stays with another document of the owner with material of its topic.
    private async Task HandOverPoolsAsync(Document document, CancellationToken cancellationToken)
    {
        var pools = await db.QuestionPools.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .Where(pool => pool.DocumentId == document.Id)
            .ToListAsync(cancellationToken);
        foreach (var pool in pools)
        {
            var rest = await db.PoolMaterials.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
                .Where(material => material.TopicId == pool.TopicId && material.OwnerId == pool.OwnerId)
                .Join(
                    db.Sections.Where(section => section.DocumentId != document.Id),
                    material => material.SectionId,
                    section => section.Id,
                    (material, section) => new { section.DocumentId, material.QuestionKeys })
                .ToListAsync(cancellationToken);
            var candidates = rest.Select(item => item.DocumentId).Distinct().ToList();
            var holder = await db.Documents.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
                .Where(item => candidates.Contains(item.Id) && item.OwnerId == pool.OwnerId)
                .OrderBy(item => item.CreatedAt)
                .ThenBy(item => item.Id)
                .FirstOrDefaultAsync(cancellationToken);
            if (holder is null)
            {
                continue;
            }

            pool.HandOver(holder, [.. rest
                .Where(item => item.DocumentId == holder.Id && item.QuestionKeys is not null)
                .SelectMany(item => item.QuestionKeys!.Split(' ', StringSplitOptions.RemoveEmptyEntries))]);
        }

        // EF sends the update before the delete, else the database cascade takes the pool.
        db.ChangeTracker.DetectChanges();
    }

    private const int MaxDeleteAttempts = 3;
}