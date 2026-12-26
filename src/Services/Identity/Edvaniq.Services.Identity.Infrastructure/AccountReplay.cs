using Edvaniq.BuildingBlocks.Application;
using Edvaniq.BuildingBlocks.Messaging;
using Edvaniq.Services.Identity.Application;
using Edvaniq.Services.Identity.Domain;

using Microsoft.EntityFrameworkCore;

namespace Edvaniq.Services.Identity.Infrastructure;

// Sends UserDeleted again too, harmless where the user is gone already.
internal sealed class AccountReplay(IdentityDbContext db, AccountDeletion deletion) : IDeletionReplay
{
    public IReadOnlyList<DeletionEntry> Export() =>
        [.. db.DeletionOperations.AsNoTracking().OrderBy(operation => operation.RequestedAt).AsEnumerable()
            .Select(operation => new DeletionEntry(operation.UserHash, operation.RequestedAt))];

    public bool IsKey(string key) => DeletedUser.IsHash(key);

    public async Task<DeletionCounts> RepeatAsync(IReadOnlyList<DeletionEntry> entries, bool dryRun, CancellationToken cancellationToken)
    {
        var hashes = entries.Select(entry => entry.Key).ToHashSet(StringComparer.Ordinal);
        var back = db.Accounts.AsNoTracking().Select(account => account.Id).AsEnumerable()
            .Where(id => hashes.Contains(DeletedUser.HashOf(id.ToString("D"))))
            .ToList();
        foreach (var id in dryRun ? [] : back)
        {
            await deletion.DeleteAsync(id, DeletionTrigger.Operator, cancellationToken);
            db.ChangeTracker.Clear();
        }

        return new DeletionCounts(back.Count);
    }
}