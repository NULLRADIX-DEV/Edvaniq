using Edvaniq.BuildingBlocks.Infrastructure;
using Edvaniq.Services.Content.Application;
using Edvaniq.Services.Content.Domain;

using Microsoft.EntityFrameworkCore;

namespace Edvaniq.Services.Content.Infrastructure;

// Across all users on purpose, the Api never registers it
internal sealed class RejectedDocuments(ContentDbContext db, TimeProvider time) : IRejectedDocuments
{
    public async Task<IReadOnlyList<RejectedDocument>> FindAsync(string title, CancellationToken cancellationToken)
    {
        var found = await Rejected()
            .Where(document => document.Title == title)
            .OrderBy(document => document.CreatedAt)
            .Select(document => new
            {
                document.Title,
                Rejected = new RejectedDocument(
                    document.Id, document.CreatedAt, document.HumanReviewPossible != true,
                    document.HumanReviewPossible == true ? document.FailureReason : null, null),
            })
            .ToListAsync(cancellationToken);

        // The database takes "Uber" for "Über"
        return [.. found.Where(document => document.Title == title).Select(document => document.Rejected)];
    }

    public Task<RejectedDocument?> FindAsync(Guid id, CancellationToken cancellationToken) =>
        Rejected()
            .Where(document => document.Id == id)
            .Select(document => new RejectedDocument(
                document.Id, document.CreatedAt, document.HumanReviewPossible != true,
                document.HumanReviewPossible == true ? document.FailureReason : null,
                document.HumanReviewPossible == true ? document.Text : null))
            .FirstOrDefaultAsync(cancellationToken);

    public async Task<ReleaseResult> ReleaseAsync(Guid id, CancellationToken cancellationToken)
    {
        if (await Rejected().FirstOrDefaultAsync(document => document.Id == id, cancellationToken) is not { } document)
        {
            return ReleaseResult.NotRejected;
        }

        if (document.HumanReviewPossible != true)
        {
            return ReleaseResult.Locked;
        }

        // A kept answer of the AI would be rejected again
        db.AiAnswers.RemoveRange(await db.AiAnswers.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .Where(answer => answer.DocumentId == id && answer.Purpose != AiAttempt.Moderation)
            .ToListAsync(cancellationToken));
        document.Release(time.GetUtcNow().UtcDateTime);
        await db.SaveChangesAsync(cancellationToken);
        return ReleaseResult.Released;
    }

    private IQueryable<Document> Rejected() =>
        db.Documents.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .Where(document => document.Status == DocumentStatus.Failed && document.FailureCode == FailureCode.Inappropriate);
}