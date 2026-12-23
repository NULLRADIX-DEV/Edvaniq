using Edvaniq.BuildingBlocks.Infrastructure;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Edvaniq.Services.Content.Infrastructure;

// A document deleted during a worker step is no error, only its charges are saved
public static class WorkerSave
{
    // True if saved, false if the document is gone.
    public static async Task<bool> SaveAsync(
        ContentDbContext db, Guid documentId, string step, ILogger logger, CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateException)
        {
            var charges = OpenCharges.Of(db);
            db.ChangeTracker.Clear();
            if (await db.Documents.IgnoreQueryFilters([ServiceDbContext.OwnerFilter]).AnyAsync(document => document.Id == documentId, cancellationToken))
            {
                throw;
            }

            await OpenCharges.SaveAsync(db, charges, cancellationToken);
            ContentLog.DocumentDeletedMeanwhile(logger, step, documentId);
            return false;
        }
    }
}