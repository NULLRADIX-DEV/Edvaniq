using Edvaniq.BuildingBlocks.Domain;

namespace Edvaniq.Services.Planning.Domain;

// The run through one block of the plan (docs/spec/glossary.md#session). Bound to the block and its topic from the
// moment it starts. A user has at most one active session: ActiveOwnerId is the owner while it runs and null once it
// ended, and the database keeps it unique, so even two starts at once leave one. Broken off it ends as Aborted (#393),
// finished as Completed (#395). A bonus review after the plan is done is a session too (IsBonus, #408).
public sealed class Session : IOwnedByUser
{
    private Session(
        Guid id, string ownerId, Guid learningGoalId, Guid blockId, DateOnly studyDay, Guid topicId, BlockKind kind, int minutes, bool topicIsNew, int currentStep, DateTime startedAt)
    {
        Id = id;
        OwnerId = ownerId;
        ActiveOwnerId = ownerId;
        LearningGoalId = learningGoalId;
        BlockId = blockId;
        StudyDay = studyDay;
        TopicId = topicId;
        Kind = kind;
        Minutes = minutes;
        TopicIsNew = topicIsNew;
        CurrentStep = currentStep;
        StartedAt = startedAt;
        LastActivityAt = startedAt;
    }

    public Guid Id { get; private set; }

    public string OwnerId { get; private set; }

    // The owner while the session runs, null once it ended.
    public string? ActiveOwnerId { get; private set; }

    public Guid LearningGoalId { get; private set; }

    // The block of the plan (DayBlocks), with the day it was planned for. A bonus review has a block id of its own that
    // is never in a plan.
    public Guid BlockId { get; private set; }

    // A bonus review after the plan was done (#408): no block of the plan, it never makes a block done.
    public bool IsBonus { get; private set; }

    public DateOnly StudyDay { get; private set; }

    public Guid TopicId { get; private set; }

    public BlockKind Kind { get; private set; }

    public int Minutes { get; private set; }

    // Whether the topic was new when the session started (#377). Kept, so the steps stay as they were even after the
    // topic got introduced in this session or LearningEngine answers differently.
    public bool TopicIsNew { get; private set; }

    public IReadOnlyList<SessionStep> Steps => SessionSteps.For(Kind, TopicIsNew, Review?.IsEmpty ?? true, QuizQuestions ?? SessionSteps.QuizQuestions);

    // Fixed at the start, null for a session from before #1267
    public int? QuizQuestions { get; private set; }

    // UTC.
    public DateTime StartedAt { get; private set; }

    // UTC, null while it runs.
    public DateTime? EndedAt { get; private set; }

    public bool IsActive => EndedAt is null;

    public SessionOutcome Outcome { get; private set; } = SessionOutcome.Running;

    // The index in Steps the user is at (#393). Only ever moves forward, and a session started again on a block takes it
    // over from the one broken off, so it goes on where that one stopped.
    public int CurrentStep { get; private set; }

    // Active learning time so far (ActiveTime, #394), counted at every signal: the start, moving on, breaking off and the
    // activity the client reports while the user works on a step.
    // Kept in milliseconds, whole seconds would lose up to one at every signal.
    public long ActiveMilliseconds { get; private set; }

    public int ActiveSeconds => (int)(ActiveMilliseconds / 1000);

    // the part of it on the study day of the last signal
    public long ActiveDayMilliseconds { get; private set; }

    // the part of it in the week of the last signal
    public long ActiveWeekMilliseconds { get; private set; }

    // UTC, the last signal. Also the concurrency token, so of two signals at once only one counts the gap.
    public DateTime LastActivityAt { get; private set; }

    // null for a session started before there were reviews
    public Review? Review { get; private set; }

    // previous: the session broken off last on this block. The new one goes on from its step with its steps, even if the
    // topic got introduced since.
    public static Session Start(
        Guid id, string ownerId, Guid learningGoalId, DateOnly studyDay, DayBlock block, DateTime startedAt, bool topicIsNew = false, Session? previous = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(ownerId);
        ArgumentNullException.ThrowIfNull(block);
        if (block.Done)
        {
            throw new InvalidOperationException("A block that is done can't be started again.");
        }

        if (previous is not null && (previous.BlockId != block.Id || previous.Outcome != SessionOutcome.Aborted))
        {
            throw new ArgumentException("Only a session broken off on the same block can be gone on from.", nameof(previous));
        }

        return new Session(
            id,
            ownerId,
            learningGoalId,
            block.Id,
            studyDay,
            block.Block.TopicId,
            block.Block.Kind,
            block.Block.Minutes,
            previous?.TopicIsNew ?? topicIsNew,
            previous?.CurrentStep ?? 0,
            Stored(startedAt))
        {
            // Assessment keeps the quiz of a block, new minutes don't change it
            QuizQuestions = previous is null ? SessionSteps.QuestionsFor(block.Block, topicIsNew) : previous.QuizQuestions,
        };
    }

    // A bonus review on the topic (BonusReview.TopicOf), with a new block id: started again, it is a new review with a
    // quiz of its own. The topic was introduced already, so there is no introduction unit.
    public static Session StartBonus(Guid id, string ownerId, Guid learningGoalId, Guid blockId, DateOnly studyDay, Guid topicId, DateTime startedAt)
    {
        ArgumentException.ThrowIfNullOrEmpty(ownerId);
        return new Session(
            id, ownerId, learningGoalId, blockId, studyDay, topicId, BlockKind.Review, BonusReview.Minutes, topicIsNew: false, currentStep: 0, Stored(startedAt))
        {
            IsBonus = true,
            QuizQuestions = SessionSteps.QuizQuestions,
        };
    }

    public void Attach(Review review)
    {
        ArgumentNullException.ThrowIfNull(review);
        if (review.SessionId != Id || review.OwnerId != OwnerId)
        {
            throw new ArgumentException("The review belongs to another session.", nameof(review));
        }

        Review = review;
    }

    // #459: null when the review can be put together again
    public ReviewRenewal? RenewalRefused =>
        !IsActive ? ReviewRenewal.Ended
        : CurrentStep > 0 ? ReviewRenewal.Passed
        : Review is { CanBeRenewed: true } ? null
        : ReviewRenewal.Unchanged;

    // Counts as activity, LastActivityAt guards against a step taken at the same time
    public ReviewRenewal RenewReview(Review next, DateTime at)
    {
        ArgumentNullException.ThrowIfNull(next);
        if (RenewalRefused is { } refused)
        {
            return refused;
        }

        if (!Review!.TryRenew(next))
        {
            return ReviewRenewal.Unchanged;
        }

        Count(at);
        return ReviewRenewal.Renewed;
    }

    // Ends the session as broken off. False when it ended already, then nothing changes.
    public bool Abort(DateTime endedAt)
    {
        if (!IsActive)
        {
            return false;
        }

        End(endedAt, SessionOutcome.Aborted);
        return true;
    }

    // Ends the session as finished (#395), from whichever step: the client decides when the user is done, the steps
    // count as gone through. False when it ended already, then nothing changes.
    public bool Complete(DateTime endedAt)
    {
        if (!IsActive)
        {
            return false;
        }

        CurrentStep = Steps.Count - 1;
        End(endedAt, SessionOutcome.Completed);
        return true;
    }

    // The block as it was planned, done once the session is finished. A bonus review has none.
    public DoneBlock ToDoneBlock() =>
        IsBonus ? throw new InvalidOperationException("A bonus review is no block of the plan.") : DoneBlock.Create(BlockId, OwnerId, LearningGoalId, StudyDay, new Block(TopicId, Minutes, Kind), EndedAt
            ?? throw new InvalidOperationException("A session that runs has no done block."));

    // The topic whose unit "Neues Thema" was finished in this session (docs/spec/events.md#felder): when finished, or
    // broken off past the unit. Empty for a topic that wasn't new.
    public IReadOnlyList<Guid> IntroducedTopicIds()
    {
        var unit = Steps.ToList().FindIndex(step => step.Kind == SessionStepKind.IntroductionUnit);
        var passed = Outcome == SessionOutcome.Completed || (Outcome == SessionOutcome.Aborted && CurrentStep > unit);
        return unit >= 0 && passed ? [TopicId] : [];
    }

    // When the unit on the block started (#1040): the start of the first session on it up to this one, broken off ones
    // included, as a block broken off and started again is one unit with one quiz (SessionResult.ChainOf).
    public DateTime UnitStartedAt(IEnumerable<Session> sessionsOnBlock) => SessionResult.ChainOf(this, sessionsOnBlock)[0].StartedAt;

    private void End(DateTime endedAt, SessionOutcome outcome)
    {
        Count(endedAt);
        EndedAt = Stored(endedAt);
        ActiveOwnerId = null;
        Outcome = outcome;
    }

    // Moves to the step, never back: a step at or before the current one changes nothing, so a repeated call is harmless.
    public SessionAdvance Advance(int step, DateTime at)
    {
        if (!IsActive)
        {
            return SessionAdvance.Ended;
        }

        if (step < 0 || step >= Steps.Count)
        {
            return SessionAdvance.NoSuchStep;
        }

        // Any call with a real step on a running session is a signal of the user (#394).
        Count(at);
        if (step <= CurrentStep)
        {
            return SessionAdvance.Unchanged;
        }

        CurrentStep = step;
        return SessionAdvance.Advanced;
    }

    // The user is working on the session. False once it ended: time after the end never counts.
    public bool RecordActivity(DateTime at)
    {
        if (!IsActive)
        {
            return false;
        }

        Count(at);
        return true;
    }

    private void Count(DateTime at)
    {
        var stored = Stored(at);
        ActiveMilliseconds += (long)ActiveTime.Between(LastActivityAt, stored).TotalMilliseconds;
        if (stored > LastActivityAt)
        {
            (ActiveDayMilliseconds, ActiveWeekMilliseconds) =
                new ActivePeriod(ActiveDayMilliseconds, ActiveWeekMilliseconds).Next(LastActivityAt, stored);
            LastActivityAt = stored;
        }
    }

    // Whole microseconds, as the database keeps them, so the session read back is the one stored.
    private static DateTime Stored(DateTime value) => value.AddTicks(-(value.Ticks % 10));
}

public enum SessionOutcome
{
    Running,

    // Broken off (#393): the answers count, the block stays open and goes on from here.
    Aborted,

    // Finished (#395): the block is done.
    Completed,
}

public enum ReviewRenewal
{
    Renewed,

    // Nothing was missing, or it still is.
    Unchanged,

    // The user is past the review.
    Passed,
    Ended,
}

public enum SessionAdvance
{
    Advanced,
    Unchanged,
    NoSuchStep,
    Ended,
}