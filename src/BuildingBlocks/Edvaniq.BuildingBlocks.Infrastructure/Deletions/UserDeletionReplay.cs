using Edvaniq.BuildingBlocks.Application;
using Edvaniq.BuildingBlocks.Messaging;

using Microsoft.EntityFrameworkCore;

namespace Edvaniq.BuildingBlocks.Infrastructure.Deletions;

// Knows deleted users only by their hash and compares it with the owners of all rows.
internal sealed class UserDeletionReplay<TContext>(TContext db, IUserDeletion deletion) : IDeletionReplay
    where TContext : ServiceDbContext
{
    public IReadOnlyList<DeletionEntry> Export() =>
        [.. db.Set<DeletedUser>().AsNoTracking().OrderBy(user => user.DeletedAt).AsEnumerable()
            .Select(user => new DeletionEntry(user.Hash, user.DeletedAt))];

    public bool IsKey(string key) => DeletedUser.IsHash(key);

    public async Task<DeletionCounts> RepeatAsync(IReadOnlyList<DeletionEntry> entries, bool dryRun, CancellationToken cancellationToken)
    {
        var hashes = entries.Select(entry => entry.Key).ToHashSet(StringComparer.Ordinal);
        var back = UserDataRemover<TContext>.OwnerIds(db).Where(owner => hashes.Contains(DeletedUser.HashOf(owner))).ToList();
        if (dryRun)
        {
            return new DeletionCounts(back.Count);
        }

        foreach (var owner in back)
        {
            await deletion.DeleteAsync(owner, cancellationToken);
            db.SaveChanges();
            db.ChangeTracker.Clear();
        }

        // The others too, a late event could still bring their data.
        var remembered = db.Set<DeletedUser>().AsNoTracking().Select(user => user.Hash).ToHashSet(StringComparer.Ordinal);
        db.Set<DeletedUser>().AddRange(entries
            .Where(entry => !remembered.Contains(entry.Key))
            .Select(entry => DeletedUser.FromHash(entry.Key, entry.DeletedAt)));
        db.SaveChanges();
        return new DeletionCounts(back.Count);
    }
}