using Edvaniq.BuildingBlocks.Application;
using Edvaniq.Services.Planning.Domain;

using Microsoft.Extensions.Logging;

namespace Edvaniq.Services.Planning.Application;

// Breaking a session off, moving it on (#393), the user's activity in it (#394) and finishing it (#395). The answers given
// so far are with Assessment and LearningEngine already, so breaking off only ends the session here: the block stays
// open and counts as started (#407). Finishing marks the block done. Every change is a signal for the active learning
// time, its moment comes from the server's clock.
public sealed class SessionChanges(
    ISessions sessions, IDoneBlocks doneBlocks, IEventOutbox outbox, TimeProvider time, ILogger<SessionChanges> logger)
{
    // Two signals at once are normal, like a heartbeat while the user moves on. The second one goes again.
    public const int Attempts = 5;

    // Random, or the same signals would meet again.
    public static readonly TimeSpan ShortestPause = TimeSpan.FromMilliseconds(10);
    public static readonly TimeSpan LongestPause = TimeSpan.FromMilliseconds(60);

    // Null for a session that isn't there or isn't the user's. A session that ended already comes back as it is and
    // nothing is sent again.
    public async Task<Session?> AbortAsync(Guid id, CancellationToken cancellationToken)
    {
        var unitStartedAt = await UnitStartedAtAsync(id, cancellationToken);
        var (ended, session) = await ChangeAsync(id, session => Ended(session, session.Abort(Now()), unitStartedAt), cancellationToken);
        LogEnd(ended, session);
        return session;
    }

    // The same for finishing. The done block and SessionCompleted go in the same save as the session, so of two finishes
    // at once only one gets through (LastActivityAt, the block's key) and the event goes out exactly once.
    public async Task<Session?> CompleteAsync(Guid id, CancellationToken cancellationToken)
    {
        var unitStartedAt = await UnitStartedAtAsync(id, cancellationToken);
        var (ended, session) = await ChangeAsync(
            id,
            session =>
            {
                if (!session.Complete(Now()))
                {
                    return false;
                }

                // A bonus review makes no block done, so the daily goal stays as it is (#408).
                if (!session.IsBonus)
                {
                    doneBlocks.Add(session.ToDoneBlock());
                }

                return Ended(session, true, unitStartedAt);
            },
            cancellationToken);
        LogEnd(ended, session);
        return session;
    }

    public Task<(SessionAdvance? Result, Session? Session)> AdvanceAsync(Guid id, int step, CancellationToken cancellationToken) =>
        ChangeAsync<SessionAdvance?>(id, session => session.Advance(step, Now()), cancellationToken);

    // The other services took a while, the session may have moved on
    public Task<(ReviewRenewal? Result, Session? Session)> RenewReviewAsync(Guid id, Review next, CancellationToken cancellationToken) =>
        ChangeAsync<ReviewRenewal?>(id, session => session.RenewReview(next, Now()), cancellationToken);

    // Null for a session that isn't there or isn't the user's, false for one that ended.
    public async Task<bool?> RecordActivityAsync(Guid id, CancellationToken cancellationToken)
    {
        var (recorded, session) = await ChangeAsync(id, session => session.RecordActivity(Now()), cancellationToken);
        return session is null ? null : recorded;
    }

    // A session that just ended tells LearningEngine which topic it introduced, also when broken off past the unit, and
    // when the unit started (#1040).
    private bool Ended(Session session, bool ended, DateTime? unitStartedAt)
    {
        if (ended)
        {
            outbox.Add(SessionEnds.EventOf(session, unitStartedAt));
        }

        return ended;
    }

    // The start of the first session on the block (Session.UnitStartedAt). Read before the change: the sessions on a
    // block only grow by a start, which can't happen while this one runs.
    private async Task<DateTime?> UnitStartedAtAsync(Guid id, CancellationToken cancellationToken) =>
        await sessions.FindAsync(id, cancellationToken) is { } session
            ? session.UnitStartedAt(await sessions.OnBlockAsync(session.BlockId, cancellationToken))
            : null;

    private async Task<(T? Result, Session? Session)> ChangeAsync<T>(Guid id, Func<Session, T> change, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            if (await sessions.FindForChangeAsync(id, cancellationToken) is not { } session)
            {
                return (default, null);
            }

            var result = change(session);
            if (await sessions.TrySaveAsync(cancellationToken))
            {
                return (result, session);
            }

            if (attempt == Attempts)
            {
                PlanningLog.ChangeGaveUp(logger, id, Attempts);
                throw new SessionBusyException(id);
            }

            PlanningLog.ChangeConflict(logger, id, attempt);
            await Task.Delay(ShortestPause + ((LongestPause - ShortestPause) * Random.Shared.NextDouble()), time, cancellationToken);
        }
    }

    // Only once the end is stored. One that ended before (a second finish, or a finish after breaking off) says so.
    private void LogEnd(bool ended, Session? session)
    {
        if (session is null)
        {
            return;
        }

        var outcome = session.Outcome == SessionOutcome.Completed ? "completed" : "aborted";
        if (ended)
        {
            var duration = (long)(session.EndedAt!.Value - session.StartedAt).TotalSeconds;
            PlanningLog.SessionEnded(logger, session.Id, outcome, duration, session.ActiveSeconds);
        }
        else if (!session.IsActive)
        {
            PlanningLog.SessionEndedAlready(logger, session.Id, outcome);
        }
    }

    private DateTime Now() => time.GetUtcNow().UtcDateTime;
}