using Edvaniq.Services.Planning.Domain;

namespace Edvaniq.Services.Planning.Application;

// The sessions of the current user.
public interface ISessions
{
    Task<Session?> ActiveAsync(CancellationToken cancellationToken);

    // Null for a session that isn't there or isn't the user's.
    Task<Session?> FindAsync(Guid id, CancellationToken cancellationToken);

    // The same, tracked, so SaveAsync stores what changed on it.
    Task<Session?> FindForChangeAsync(Guid id, CancellationToken cancellationToken);

    // The session broken off last on the block, null if there is none.
    Task<Session?> LastAbortedAsync(Guid blockId, CancellationToken cancellationToken);

    // Every session of the user on the block, running or ended (#403).
    Task<IReadOnlyList<Session>> OnBlockAsync(Guid blockId, CancellationToken cancellationToken);

    // #558: whether the user ever started one for the goal, however it ended
    Task<bool> AnyOfGoalAsync(Guid learningGoalId, CancellationToken cancellationToken);

    // #459: the goal's finished reviews of that day, one entry per session, without bonus reviews
    Task<IReadOnlyList<ReviewedBlock>> ReviewedOnAsync(DateOnly studyDay, Guid learningGoalId, CancellationToken cancellationToken);

    // False when the user has an active session already, the database lets only one through.
    Task<bool> TryAddAsync(Session session, CancellationToken cancellationToken);

    // False when another change of the session was stored first (its LastActivityAt moved on). Nothing is stored then,
    // and FindForChangeAsync reads the session afresh.
    Task<bool> TrySaveAsync(CancellationToken cancellationToken);
}