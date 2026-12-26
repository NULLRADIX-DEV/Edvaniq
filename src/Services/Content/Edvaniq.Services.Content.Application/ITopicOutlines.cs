using Edvaniq.Services.Content.Domain;

namespace Edvaniq.Services.Content.Application;

// The current user's topic outlines, the owner comes from the token.
public interface ITopicOutlines
{
    Task<OutlineView?> FindAsync(Guid id, CancellationToken cancellationToken);

    Task<OutlineView?> NewestAsync(Guid learningGoalId, CancellationToken cancellationToken);

    // A new outline for the worker, or the user's pending one. The caller checked the goal is the user's.
    Task<TopicOutline> RequestAsync(
        Guid learningGoalId, string subject, string? goal, int weeks, bool direct, CancellationToken cancellationToken);

    // All or nothing, the same topics again change nothing. The view is null unless confirmed
    Task<(OutlineConfirmResult Result, OutlineView? Outline)> ConfirmAsync(
        Guid id, IReadOnlyList<OutlineTopic> topics, CancellationToken cancellationToken);
}

public enum OutlineConfirmResult
{
    Confirmed,
    NotFound,
    NotReady,
    AlreadyConfirmed,
    GoalHasLessons,
}

// Lessons lacks those whose document the user deleted.
public sealed record OutlineView(TopicOutline Outline, IReadOnlyList<LessonState> Lessons);

public sealed record LessonState(
    int Position, Guid DocumentId, DocumentStatus Status, FailureCode? FailureCode, string? FailureReason, bool Writing, LessonWait? Wait)
{
    // Null unless the text still waits
    public static LessonWait? WaitOf(DateTime? nextAttemptAt, int outages, bool aiStopped, DateTime now) =>
        aiStopped || outages > 0 ? new(LessonWaitReason.Ai, null)
        : nextAttemptAt > now ? new(LessonWaitReason.Quota, nextAttemptAt)
        : new(LessonWaitReason.Turn, null);
}

// StartsAt is only known for the quota
public sealed record LessonWait(LessonWaitReason Reason, DateTime? StartsAt);

public enum LessonWaitReason
{
    Turn,
    Quota,
    Ai,
}