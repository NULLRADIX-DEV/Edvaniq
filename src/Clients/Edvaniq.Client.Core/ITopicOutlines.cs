namespace Edvaniq.Client.Core;

// #562: a topic outline for a goal without material, in Content.
public interface ITopicOutlines
{
    // The newest one of the goal, NotFound if there is none.
    Task<CallOutcome<TopicOutline>> LatestAsync(Guid learningGoalId, CancellationToken cancellationToken = default);

    // While one is pending Content gives that one back, even if it belongs to another goal.
    Task<CallOutcome<TopicOutline>> RequestAsync(OutlineRequest request, CancellationToken cancellationToken = default);

    // The whole outline at once, sending the same again changes nothing.
    Task<CallOutcome<OutlineConfirmation>> ConfirmAsync(
        Guid id, IReadOnlyList<OutlineTopic> topics, CancellationToken cancellationToken = default);
}

// Direct: Content takes the topics over without asking the user.
public sealed record OutlineRequest(Guid LearningGoalId, string Subject, string? Goal, int Weeks, bool Direct = false)
{
    // The goal of an area is what the user typed first, so the AI doesn't ask back again
    public static OutlineRequest StraightAway(Guid learningGoalId, string subject, string? goal = null) =>
        new(learningGoalId, subject, goal, OutlineValues.DirectWeeks, Direct: true);
}

// Inappropriate means the same input would fail again.
public sealed record TopicOutline(
    Guid Id,
    Guid LearningGoalId,
    string Subject,
    string? Goal,
    int Weeks,
    OutlineStatus Status,
    IReadOnlyList<OutlineTopic> Topics,
    string? FailureReason = null,
    bool Inappropriate = false,
    bool Confirmed = false,
    bool Direct = false,
    IReadOnlyList<string>? Areas = null);

// In the order to learn them. A confirmed topic has a lesson until the user deletes it.
public sealed record OutlineTopic(string Name, IReadOnlyList<string> Subtopics, OutlineLesson? Lesson = null);

// The text the AI writes for a topic. DocumentId is what a retry needs.
public sealed record OutlineLesson(LessonStatus Status, Guid? DocumentId = null, string? FailureReason = null);

public enum OutlineStatus
{
    Pending,
    Ready,
    Failed,

    // The topic can mean several things, Areas names them.
    Unclear,
}

public enum LessonStatus
{
    // Its turn hasn't come yet.
    Waiting,
    WaitingForQuota,
    WaitingForAi,
    Writing,
    Questions,
    Ready,
    Failed,
}

public sealed record OutlineConfirmation(
    TopicOutline? Outline = null,
    OutlineRefusal Refusal = OutlineRefusal.Other,
    IReadOnlyList<OutlineNameError>? NameErrors = null);

// Topic counts from 0, Subtopic is null when the topic itself is meant.
public sealed record OutlineNameError(int Topic, int? Subtopic, string Text);

// The code of a 400 or 409. Other is one this version doesn't know.
public enum OutlineRefusal
{
    Other,
    TooManyTopics,
    TooManySubtopics,
    NotReady,
    AlreadyConfirmed,
    GoalHasLessons,
}

// The limits of Content, OutlineValuesTests in the architecture tests holds both sides together.
public static class OutlineValues
{
    public const int SubjectMaxLength = 80;

    public const int GoalMaxLength = 200;

    public const int MaxWeeks = 52;

    public const int DirectWeeks = 2;

    public const int MaxTopics = 20;

    public const int MaxSubtopics = 6;

    // The field names Content uses in a validation problem.
    public static class Fields
    {
        public const string Subject = "subject";

        public const string Goal = "goal";

        public const string Weeks = "weeks";

        public static readonly IReadOnlyList<string> All = [Subject, Goal, Weeks];
    }
}