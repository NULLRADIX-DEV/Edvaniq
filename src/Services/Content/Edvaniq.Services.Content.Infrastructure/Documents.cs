using Edvaniq.BuildingBlocks.Application;
using Edvaniq.Services.Content.Application;
using Edvaniq.Services.Content.Contracts;
using Edvaniq.Services.Content.Domain;

using Microsoft.EntityFrameworkCore;

using MySql.Data.MySqlClient;

namespace Edvaniq.Services.Content.Infrastructure;

// No query here mentions the owner: the filter of ServiceDbContext adds it to every one of them.
internal sealed class Documents(
    ContentDbContext db, ICurrentUser currentUser, ITestDoubleCaller caller, IEventOutbox outbox, IFiles files, TimeProvider time) : IDocuments
{
    public async Task<Document> PasteAsync(
        LearningGoalInfo learningGoal, string? title, string text, string confirmation, CancellationToken cancellationToken)
    {
        var document = Document.Paste(
            currentUser.Id,
            learningGoal.Id,
            title,
            text,
            time.GetUtcNow().UtcDateTime,
            caller.UsesTestDouble);
        document.IdentifyBy(MaterialHash.OfText(text));
        document.ConfirmMaterial(confirmation, time.GetUtcNow().UtcDateTime);
        await AddAsync(document, cancellationToken);
        return document;
    }

    public async Task<Document> UploadAsync(
        LearningGoalInfo learningGoal, string? fileName, Guid fileId, FileFormat format, string contentHash, string confirmation,
        CancellationToken cancellationToken)
    {
        var document = Document.Upload(
            currentUser.Id,
            learningGoal.Id,
            fileName,
            fileId,
            format,
            time.GetUtcNow().UtcDateTime,
            caller.UsesTestDouble);
        document.IdentifyBy(contentHash);
        document.ConfirmMaterial(confirmation, time.GetUtcNow().UtcDateTime);
        await AddAsync(document, cancellationToken);

        return document;
    }

    // #530: refused before the save, or by the index when two come at once.
    private async Task AddAsync(Document document, CancellationToken cancellationToken)
    {
        if (await ExistingAsync(document, cancellationToken) is { } existing)
        {
            throw new DuplicateMaterialException(existing);
        }

        db.Documents.Add(document);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception)
        {
            // The caller deletes the file next, through the same context. A document still in it would go along.
            db.Entry(document).State = EntityState.Detached;
            if (exception.InnerException is MySqlException { Number: DuplicateKey } duplicate
                && duplicate.Message.Contains(ContentDbContext.DuplicateIndex, StringComparison.Ordinal)
                && await ExistingAsync(document, cancellationToken) is { } first)
            {
                throw new DuplicateMaterialException(first);
            }

            throw;
        }
    }

    private Task<Guid?> ExistingAsync(Document document, CancellationToken cancellationToken) =>
        db.Documents
            .Where(item => item.LearningGoalId == document.LearningGoalId && item.ContentHash == document.ContentHash)
            .Select(item => (Guid?)item.Id)
            .FirstOrDefaultAsync(cancellationToken);

    public Task<int> CountInGoalAsync(Guid learningGoalId, CancellationToken cancellationToken) =>
        db.Documents.CountAsync(document => document.LearningGoalId == learningGoalId, cancellationToken);

    // Leaves the text in the database, ten documents could be two megabytes of it.
    public async Task<IReadOnlyList<DocumentSummary>> ListAsync(CancellationToken cancellationToken) =>
        await db.Documents.OrderByDescending(document => document.CreatedAt)
            .Select(document => new DocumentSummary(
                document.Id, document.Title, document.Status, document.FailureReason, document.FailureCode, document.CreatedAt, document.FileId != null,
                document.Origin, document.FileFormat, document.LearningGoalId))
            .ToListAsync(cancellationToken);

    public Task<Document?> FindAsync(Guid id, CancellationToken cancellationToken) =>
        db.Documents.AsNoTracking().FirstOrDefaultAsync(document => document.Id == id, cancellationToken);

    public async Task<IReadOnlyList<SectionPlace>?> SectionsAsync(Guid id, CancellationToken cancellationToken)
    {
        if (!await db.Documents.AnyAsync(document => document.Id == id, cancellationToken))
        {
            return null;
        }

        var sections = await db.Sections.AsNoTracking()
            .Where(section => section.DocumentId == id)
            .OrderBy(section => section.Ordinal)
            .ToListAsync(cancellationToken);
        var pages = await db.DocumentPages.AsNoTracking()
            .Where(page => page.DocumentId == id)
            .ToListAsync(cancellationToken);
        return [.. sections.Select(section =>
        {
            var (from, to) = section.PagesIn(pages);
            return new SectionPlace(section.Id, section.Ordinal, from, to);
        })];
    }

    // A PDF only needs its pages, every other document the window around the section. The document's text is read
    // only for that window.
    public async Task<SectionSource?> SourceAsync(Guid sectionId, CancellationToken cancellationToken)
    {
        var section = await db.Sections.AsNoTracking().FirstOrDefaultAsync(item => item.Id == sectionId, cancellationToken);
        if (section is null)
        {
            return null;
        }

        var document = await db.Documents.AsNoTracking()
            .Where(item => item.Id == section.DocumentId)
            .Select(item => new { item.Id, item.Title, item.FileFormat, item.FileId })
            .FirstOrDefaultAsync(cancellationToken);
        if (document is null)
        {
            return null;
        }

        if (document.FileFormat == FileFormat.Pdf)
        {
            var pages = await db.DocumentPages.AsNoTracking().Where(page => page.DocumentId == document.Id).ToListAsync(cancellationToken);
            var (from, to) = section.PagesIn(pages);
            return new SectionSource(document.Id, section.Id, section.Ordinal, document.Title, document.FileFormat, document.FileId is not null, from, to, null);
        }

        var text = await db.Documents.AsNoTracking()
            .Where(item => item.Id == document.Id)
            .Select(item => item.Text)
            .FirstAsync(cancellationToken);
        var neighbours = await db.Sections.AsNoTracking()
            .Where(item => item.DocumentId == document.Id && item.Ordinal >= section.Ordinal - 1 && item.Ordinal <= section.Ordinal + 1)
            .ToListAsync(cancellationToken);
        return new SectionSource(
            document.Id, section.Id, section.Ordinal, document.Title, document.FileFormat, document.FileId is not null, null, null, SourceWindow.Around(text, section, neighbours));
    }

    // The status is a concurrency token: of two retries at once only the first save wins, the second finds the
    // document no longer failed.
    public async Task<(RetryResult Result, Document? Document)> RetryAsync(Guid id, CancellationToken cancellationToken)
    {
        var document = await db.Documents.FirstOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (document is null)
        {
            return (RetryResult.NotFound, null);
        }

        if (document.Status != DocumentStatus.Failed)
        {
            return (RetryResult.NotFailed, document);
        }

        document.Retry(time.GetUtcNow().UtcDateTime);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            db.ChangeTracker.Clear();
            return (RetryResult.NotFailed, await FindAsync(id, cancellationToken));
        }

        return (RetryResult.Started, document);
    }

    public async Task<ReopenResult> ReopenAsync(Guid id, CancellationToken cancellationToken)
    {
        var document = await db.Documents.FirstOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (document is null)
        {
            return ReopenResult.NotFound;
        }

        if (document.Status != DocumentStatus.Ready)
        {
            return ReopenResult.NotReady;
        }

        document.ReopenForQuestions(time.GetUtcNow().UtcDateTime);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            db.ChangeTracker.Clear();
            return ReopenResult.NotReady;
        }

        return ReopenResult.Reopened;
    }

    // A worker may save the document between our read and our save, then the status no longer matches and we read it
    // again. Its own save fails once the row is gone, so nothing of the document goes out after DocumentDeleted. The
    // uploaded file goes first, bytes and row, as with UserDeleted: if the rest fails, a second try finds only the
    // document left.
    public async Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            var document = await db.Documents.FirstOrDefaultAsync(item => item.Id == id, cancellationToken);
            if (document is null)
            {
                return false;
            }

            if (document.FileId is { } fileId)
            {
                await files.DeleteAsync(fileId, cancellationToken);
            }

            await HandOverPoolsAsync(document, cancellationToken);
            db.Documents.Remove(document);

            // A summary that rests on the document goes with it (#344), the next request makes a new one from what's left.
            db.TopicSummaries.RemoveRange(await db.TopicSummaries
                .Where(summary => summary.Sections.Any(section => section.DocumentId == id))
                .ToListAsync(cancellationToken));
            outbox.Add(new DocumentDeleted(document.OwnerId, document.Id, document.LearningGoalId));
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
        var pools = await db.QuestionPools.Where(pool => pool.DocumentId == document.Id).ToListAsync(cancellationToken);
        foreach (var pool in pools)
        {
            var rest = await db.PoolMaterials
                .Where(material => material.TopicId == pool.TopicId && material.OwnerId == pool.OwnerId)
                .Join(
                    db.Sections.Where(section => section.DocumentId != document.Id),
                    material => material.SectionId,
                    section => section.Id,
                    (material, section) => new { section.DocumentId, material.QuestionKeys })
                .ToListAsync(cancellationToken);
            var candidates = rest.Select(item => item.DocumentId).Distinct().ToList();
            var holder = await db.Documents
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

    private const int DuplicateKey = 1062;
}