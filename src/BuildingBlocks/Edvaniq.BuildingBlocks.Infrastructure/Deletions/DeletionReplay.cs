using System.Globalization;

using Edvaniq.BuildingBlocks.Application;

using Microsoft.EntityFrameworkCore;

using MySql.Data.MySqlClient;

namespace Edvaniq.BuildingBlocks.Infrastructure.Deletions;

// For things with a random id. The owner comes from the restored rows, the list names nobody.
public abstract class DeletionReplay(ServiceDbContext db) : IDeletionReplay
{
    private const int ChunkSize = 200;
    private const int DuplicateKey = 1062;
    private const int Tries = 5;

    // Whether a missing choice changes what gets deleted here.
    protected virtual bool NeedsChoice => false;

    public IReadOnlyList<DeletionEntry> Export() =>
        [.. Remembered().Select(item => new DeletionEntry(item.Id.ToString("D"), item.DeletedAt, item.Choice))];

    public bool IsKey(string key) => Guid.TryParseExact(key, "D", out _);

    public async Task<DeletionCounts> RepeatAsync(IReadOnlyList<DeletionEntry> entries, bool dryRun, CancellationToken cancellationToken)
    {
        var listed = entries.ToDictionary(entry => Guid.Parse(entry.Key, CultureInfo.InvariantCulture));
        var remembered = Remembered().Select(item => (item.OwnerId, item.Id)).ToHashSet();
        var back = listed.Keys.Chunk(ChunkSize)
            .SelectMany(ids => Find(ids))
            .Distinct()
            .Where(row => !remembered.Contains((row.OwnerId, row.Id)))
            .ToList();
        var withoutChoice = 0;
        foreach (var (owner, id) in back)
        {
            var entry = listed[id];
            withoutChoice += NeedsChoice && entry.Choice is null ? 1 : 0;
            if (!dryRun)
            {
                await DeleteAndSaveAsync(owner, id, entry, cancellationToken);
            }
        }

        if (!dryRun)
        {
            var known = back.Select(row => row.Id).Concat(remembered.Select(item => item.Id)).ToHashSet();
            await NothingFoundAsync([.. listed.Where(item => !known.Contains(item.Key)).Select(item => item.Value)], cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
        }

        return new DeletionCounts(back.Count, withoutChoice);
    }

    // An event handler can delete the same thing first, then look again.
    private async Task DeleteAndSaveAsync(string ownerId, Guid id, DeletionEntry entry, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await DeleteAsync(ownerId, id, entry, cancellationToken);
                await db.SaveChangesAsync(cancellationToken);
                db.ChangeTracker.Clear();
                return;
            }
            catch (DbUpdateException exception) when (attempt < Tries && WasFirst(exception))
            {
                db.ChangeTracker.Clear();
            }
        }
    }

    // Either its marker is there already or our rows are gone.
    private static bool WasFirst(DbUpdateException exception) =>
        exception is DbUpdateConcurrencyException || exception.InnerException is MySqlException { Number: DuplicateKey };

    // What the service noted as deleted, of all users.
    protected abstract IEnumerable<RememberedDeletion> Remembered();

    // The rows that belong to one of the ids, of all users.
    protected abstract IEnumerable<RestoredRow> Find(IReadOnlyCollection<Guid> ids);

    // Entries without a row here. The caller saves.
    protected virtual Task NothingFoundAsync(IReadOnlyList<DeletionEntry> entries, CancellationToken cancellationToken) => Task.CompletedTask;

    // The same way as the first time. The caller saves.
    protected abstract Task DeleteAsync(string ownerId, Guid id, DeletionEntry entry, CancellationToken cancellationToken);
}

public sealed record RememberedDeletion(string OwnerId, Guid Id, DateTime DeletedAt, bool? Choice = null);

public sealed record RestoredRow(string OwnerId, Guid Id);