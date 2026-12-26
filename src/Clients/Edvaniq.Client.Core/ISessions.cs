namespace Edvaniq.Client.Core;

// The user's learning sessions, from Planning through the web host
public interface ISessions
{
    // Starts the session of a block of today's plan or brings back the user's running one
    Task<CallOutcome<SessionInfo>> StartAsync(Guid blockId, CancellationToken cancellationToken = default);

    // #408: bonus review or the running session, Rejected without a practised topic
    Task<CallOutcome<SessionInfo>> StartBonusAsync(CancellationToken cancellationToken = default);

    // The session as it is now, NotFound if missing or another user's, only here with TopicRemoved and GoalCompleted
    Task<CallOutcome<SessionInfo>> GetAsync(Guid sessionId, CancellationToken cancellationToken = default);

    // Only forward. Rejected once ended, a topic gone from the goal ends it
    Task<CallOutcome<SessionInfo>> AdvanceAsync(Guid sessionId, int step, CancellationToken cancellationToken = default);

    // Both give the session as it is when it has ended already.
    Task<CallOutcome<SessionInfo>> CompleteAsync(Guid sessionId, CancellationToken cancellationToken = default);

    Task<CallOutcome<SessionInfo>> AbortAsync(Guid sessionId, CancellationToken cancellationToken = default);

    // #459: asks for what is missing in the review, Rejected once the user is past it
    Task<CallOutcome<SessionInfo>> RenewReviewAsync(Guid sessionId, CancellationToken cancellationToken = default);

    // #399: the user is working on it, a lost signal stays lost and never throws
    Task ReportActivityAsync(Guid sessionId, CancellationToken cancellationToken = default);
}

// Existing: brought back a running one. CurrentStep indexes Steps, Bonus marks a bonus review
public sealed record SessionInfo(
    Guid Id,
    Guid BlockId,
    Guid TopicId,
    bool Existing,
    IReadOnlyList<SessionStep> Steps,
    int CurrentStep,
    SessionOutcome? Outcome,
    bool Bonus,
    bool TopicRemoved = false,
    bool GoalCompleted = false,
    SessionReview? Review = null)
{
    public bool Running => Outcome == SessionOutcome.Running;
}

// Kind null when unknown, Empty means nothing to do, Questions is the quiz size if given
public sealed record SessionStep(SessionStepKind? Kind, bool Empty, int? Questions);

// #459: Cards null means none. The Missing ones gave Planning no answer, the rest is there anyway
public sealed record SessionReview(
    ReviewCards? Cards, IReadOnlyList<Guid> QuestionIds, IReadOnlyList<ReviewRefresh> Refresh, bool CardsMissing, bool QuestionsMissing)
{
    public bool HasQuestions => QuestionIds.Count + Refresh.Count > 0;

    public bool IsIncomplete => CardsMissing || QuestionsMissing;

    public bool IsSameAs(SessionReview other) =>
        (CardsMissing, QuestionsMissing, Cards?.Limit) == (other.CardsMissing, other.QuestionsMissing, other.Cards?.Limit)
        && (Cards?.TopicIds ?? []).SequenceEqual(other.Cards?.TopicIds ?? [])
        && QuestionIds.SequenceEqual(other.QuestionIds)
        && Refresh.SequenceEqual(other.Refresh);
}

// What was rated in these sessions is off the limit already
public sealed record ReviewCards(int Limit, IReadOnlyList<Guid> TopicIds, IReadOnlyList<Guid> SessionIds);

public sealed record ReviewRefresh(Guid TopicId, int Count);

public enum SessionStepKind
{
    Review,
    IntroductionUnit,
    Quiz,
}

public enum SessionOutcome
{
    Running,
    Aborted,
    Completed,
}