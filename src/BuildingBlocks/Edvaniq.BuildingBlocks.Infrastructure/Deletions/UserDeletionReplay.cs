using Edvaniq.BuildingBlocks.Application;
using Edvaniq.BuildingBlocks.Messaging;

using Microsoft.EntityFrameworkCore;

using MySql.Data.MySqlClient;

namespace Edvaniq.BuildingBlocks.Infrastructure.Deletions;

// Knows deleted users only by their hash and compares it with the owners of all rows.
internal sealed class UserDeletionReplay<TContext>(TContext db, IUserDeletion deletion) : IDeletionReplay
    where TContext : ServiceDbContext
{
    private const int DuplicateKey = 1062;
    private const int Tries = 5;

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
            await SaveAsync(() => deletion.DeleteAsync(owner, cancellationToken));
        }

        // The others too, a late event could still bring their data.
        await SaveAsync(() =>
        {
            var remembered = db.Set<DeletedUser>().AsNoTracking().Select(user => user.Hash).ToHashSet(StringComparer.Ordinal);
            db.Set<DeletedUser>().AddRange(entries
                .Where(entry => !remembered.Contains(entry.Key))
                .Select(entry => DeletedUser.FromHash(entry.Key, entry.DeletedAt)));
            return Task.CompletedTask;
        });
        return new DeletionCounts(back.Count);
    }

    // The UserDeleted handler can get to the same user first, then look again.
    private async Task SaveAsync(Func<Task> change)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await change();
                db.SaveChanges();
                db.ChangeTracker.Clear();
                return;
            }
            catch (DbUpdateException exception) when (attempt < Tries && WasDeletedMeanwhile(exception))
            {
                db.ChangeTracker.Clear();
            }
        }
    }

    private static bool WasDeletedMeanwhile(DbUpdateException exception) =>
        exception is DbUpdateConcurrencyException || exception.InnerException is MySqlException { Number: DuplicateKey };
}