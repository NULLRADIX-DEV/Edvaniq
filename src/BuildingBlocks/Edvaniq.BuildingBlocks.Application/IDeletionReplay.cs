namespace Edvaniq.BuildingBlocks.Application;

// One kind of deletion to repeat after a restore, more in docs/service-internals.md.
public interface IDeletionReplay
{
    // Everything of this kind the service remembers as deleted.
    IReadOnlyList<DeletionEntry> Export();

    bool IsKey(string key);

    // Deletes what is back. A second run finds nothing.
    Task<DeletionCounts> RepeatAsync(IReadOnlyList<DeletionEntry> entries, bool dryRun, CancellationToken cancellationToken);
}

// Key is a hash or a random id, never a name. Choice is the user's, if they made one.
public sealed record DeletionEntry(string Key, DateTime DeletedAt, bool? Choice = null);

// WithoutChoice was deleted the cautious way.
public sealed record DeletionCounts(int Deleted, int WithoutChoice = 0);

// A kind the service repeats itself, or one that only concerns others.
public sealed record DeletionKind(string Name, bool Repeated);