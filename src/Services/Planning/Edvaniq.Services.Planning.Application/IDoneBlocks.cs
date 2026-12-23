using Edvaniq.Services.Planning.Domain;

namespace Edvaniq.Services.Planning.Application;

// The done blocks of the current user. Finishing a session adds one (#395).
public interface IDoneBlocks
{
    // of all learning goals together
    Task<IReadOnlyList<DoneBlock>> OnAsync(DateOnly studyDay, CancellationToken cancellationToken);

    // Stored with the next save of the session that finished it, in the same transaction.
    void Add(DoneBlock block);
}