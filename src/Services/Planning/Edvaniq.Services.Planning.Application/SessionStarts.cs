using Edvaniq.BuildingBlocks.Application;
using Edvaniq.Services.Planning.Domain;

using Microsoft.Extensions.Logging;

namespace Edvaniq.Services.Planning.Application;

// Starts a session on a block of today's plan (#376). Topic, kind and minutes come from the plan, never from the
// caller. A user with an active session gets that one back, whichever block they asked for (docs/spec/acceptance.md
// A88), also when two starts come at once.
public sealed class SessionStarts(
    ISessions sessions,
    SessionChanges changes,
    IKnownTopics knownTopics,
    TodayPlans plans,
    SessionReviews reviews,
    ILearningGoals goals,
    ICurrentUser currentUser,
    TimeProvider time,
    ILogger<SessionStarts> logger)
{
    public async Task<SessionStart> StartAsync(Guid blockId, CancellationToken cancellationToken)
    {
        var start = await TwiceAtMostAsync(() => TryStartAsync(blockId, cancellationToken), cancellationToken);
        switch (start.Result)
        {
            case SessionStartResult.Started:
                var session = start.Session!;
                PlanningLog.SessionStarted(logger, session.Id, session.BlockId, session.Kind == BlockKind.Review ? "review" : "learn", session.Minutes);
                break;
            case SessionStartResult.Existing:
                PlanningLog.SessionGoesOn(logger, start.Session!.Id);
                break;
            case SessionStartResult.BlockDone:
                PlanningLog.BlockDone(logger, blockId);
                break;
            default:
                PlanningLog.BlockGone(logger, blockId);
                break;
        }

        return start;
    }

    // A bonus review (#408) on the weakest topic, outside the plan, so whether the plan is done is up to the client
    // (nextStep "bonusReview"). Like a block, a user with an active session gets that one back.
    public async Task<SessionStart> StartBonusAsync(CancellationToken cancellationToken)
    {
        var start = await TwiceAtMostAsync(() => TryStartBonusAsync(cancellationToken), cancellationToken);
        switch (start.Result)
        {
            case SessionStartResult.Started:
                PlanningLog.BonusStarted(logger, start.Session!.Id, start.Session.BlockId, start.Session.Minutes);
                break;
            case SessionStartResult.Existing:
                PlanningLog.SessionGoesOn(logger, start.Session!.Id);
                break;
            case SessionStartResult.MasteryUnavailable:
                PlanningLog.BonusWithoutMastery(logger);
                break;
            default:
                PlanningLog.BonusWithoutTopic(logger);
                break;
        }

        return start;
    }

    // Null: lost against a session that has ended since, one more try is free
    private async Task<SessionStart> TwiceAtMostAsync(Func<Task<SessionStart?>> start, CancellationToken cancellationToken)
    {
        var result = await start() ?? await start()
            ?? throw new InvalidOperationException("A session start lost twice against an active session that is gone.");

        // another start can change the plan while this one reads it
        return result.Session is null && await RunningAsync(cancellationToken) is { } active
            ? new SessionStart(SessionStartResult.Existing, active)
            : result;
    }

    // #402: a start can cross the removal of its topic, such a session ends here and blocks nothing
    private async Task<Session?> RunningAsync(CancellationToken cancellationToken)
    {
        var active = await sessions.ActiveAsync(cancellationToken);
        if (active is null || await knownTopics.KnowsTopicOfAsync(active, cancellationToken))
        {
            return active;
        }

        await changes.AbortAsync(active.Id, cancellationToken);
        PlanningLog.SessionAbortedTopicRemoved(logger, active.Id, active.TopicId, active.LearningGoalId);
        return null;
    }

    private async Task<SessionStart?> TryStartBonusAsync(CancellationToken cancellationToken)
    {
        if (await RunningAsync(cancellationToken) is { } active)
        {
            return new SessionStart(SessionStartResult.Existing, active);
        }

        // Without LearningEngine no topic is known to be introduced, so none would fit: that's no reason to send the user
        // away. Without Assessment every pool counts as ready, as in the plan.
        var today = await plans.TodayWithCardsAsync(cancellationToken);
        if (!today.MasteryAvailable)
        {
            return new SessionStart(SessionStartResult.MasteryUnavailable);
        }

        if (today.Bonus is not { } bonus)
        {
            return new SessionStart(SessionStartResult.NoBonusTopic);
        }

        await StoreDefaultGoalAsync(bonus.LearningGoalId, cancellationToken);
        var now = time.GetUtcNow();
        var session = Session.StartBonus(
            Guid.CreateVersion7(now), currentUser.Id, bonus.LearningGoalId, Guid.CreateVersion7(now), today.Plan.StudyDay, bonus.TopicId, now.UtcDateTime);
        session.Attach(await reviews.ComposeAsync(session, session.Minutes, today, cancellationToken));
        if (await sessions.TryAddAsync(session, cancellationToken))
        {
            return new SessionStart(SessionStartResult.Started, session);
        }

        return await RunningAsync(cancellationToken) is { } winner ? new SessionStart(SessionStartResult.Existing, winner) : null;
    }

    private async Task<SessionStart?> TryStartAsync(Guid blockId, CancellationToken cancellationToken)
    {
        if (await RunningAsync(cancellationToken) is { } active)
        {
            return new SessionStart(SessionStartResult.Existing, active);
        }

        // The block's id comes from the plan as it is worked out now. If the mastery or the question pools changed since
        // the plan was shown, an id may be gone: the caller loads the plan again (404), nothing is guessed.
        var today = await plans.TodayWithCardsAsync(cancellationToken);
        if (today.Blocks.FirstOrDefault(block => block.Id == blockId) is not { } block)
        {
            return new SessionStart(SessionStartResult.BlockNotFound);
        }

        if (block.Done)
        {
            return new SessionStart(SessionStartResult.BlockDone);
        }

        await StoreDefaultGoalAsync(block.LearningGoalId, cancellationToken);
        var now = time.GetUtcNow();

        // The steps are fixed here (#377): a topic LearningEngine can't vouch for gets the introduction unit. A block
        // broken off before goes on from where it stopped, with the same steps (#393). Its id holds the day, so only a
        // session of today's block can match.
        var previous = await sessions.LastAbortedAsync(block.Id, cancellationToken);
        var session = Session.Start(
            Guid.CreateVersion7(now), currentUser.Id, block.LearningGoalId, today.Plan.StudyDay, block, now.UtcDateTime, today.IsNew(block.Block.TopicId), previous);
        session.Attach(await ReviewAsync(session, block, previous, today, cancellationToken));
        if (await sessions.TryAddAsync(session, cancellationToken))
        {
            return new SessionStart(SessionStartResult.Started, session);
        }

        return await RunningAsync(cancellationToken) is { } winner ? new SessionStart(SessionStartResult.Existing, winner) : null;
    }

    // Goes on with the review broken off, unless other blocks used up the time since
    private async Task<Review> ReviewAsync(
        Session session, DayBlock block, Session? previous, TodayPlanResult today, CancellationToken cancellationToken)
    {
        var minutes = ReviewTime.Left(
            ReviewMinutes(today, block), await sessions.ReviewedOnAsync(session.StudyDay, session.LearningGoalId, cancellationToken));
        return previous?.Review is { } kept && (previous.CurrentStep > 0 || minutes > 0)
            ? kept.For(session.Id)
            : await reviews.ComposeAsync(session, minutes, today, cancellationToken);
    }

    // a learn block takes the minutes of its goal's review while that one is still open
    private static int ReviewMinutes(TodayPlanResult today, DayBlock block) =>
        block.Block.Kind == BlockKind.Review
            ? block.Block.Minutes
            : today.Blocks
                .Where(entry => !entry.Done && entry.LearningGoalId == block.LearningGoalId && entry.Block.Kind == BlockKind.Review)
                .Sum(entry => entry.Block.Minutes);

    // a session needs its goal in the database, only the default goal may not be there yet
    private async Task StoreDefaultGoalAsync(Guid learningGoalId, CancellationToken cancellationToken)
    {
        if (learningGoalId == await goals.DefaultIdAsync(cancellationToken))
        {
            await goals.DefaultAsync(cancellationToken);
        }
    }
}

public sealed record SessionStart(SessionStartResult Result, Session? Session = null);

public enum SessionStartResult
{
    Started,

    // The user's active session, the one they had before.
    Existing,

    // Today's plan has no block with this id (any more).
    BlockNotFound,

    BlockDone,

    // Bonus review only (#408): no introduced topic with a ready question pool.
    NoBonusTopic,

    // Bonus review only: LearningEngine couldn't be asked, so the weakest topic isn't known.
    MasteryUnavailable,
}