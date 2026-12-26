using Edvaniq.Services.Planning.Application;
using Edvaniq.Services.Planning.Domain;

namespace Edvaniq.Services.Planning.Api;

// Today's plan and the week of the user from the token. The blocks done today stay as they were, the open ones are
// worked out on every call (#375).
internal static class PlanEndpoints
{
    public static IEndpointRouteBuilder MapPlanEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/plan/today", async (TodayPlans plans, CancellationToken cancellationToken) =>
        {
            var today = await plans.TodayWithCardsAsync(cancellationToken);
            return new TodayPlanResponse(
                today.Plan.StudyDay,
                BlocksOf(today.Blocks, today.Reasons),
                ReasonOf(today.Blocks.Count > 0 ? null : today.Plan.Empty),
                today.MasteryAvailable,
                today.Plan.Shortened,
                today.QuestionPoolsAvailable,
                today.Plan.NotReady,
                today.DailyGoal switch
                {
                    DailyGoalState.Reached => "reached",
                    DailyGoalState.Open => "open",
                    _ => "none",
                },
                today.NextBlockId,
                today.NextExam,
                TodayPlanner.DaysToExam(today.Plan.StudyDay, today.NextExam),
                GoalsOf(today),
                today.Cards is null ? null : today.CardsToReview,
                today.Cards is not null);
        });

        // #379: the days from today on, today exactly as /plan/today.
        app.MapGet("/plan/week", async (WeekPlans plans, CancellationToken cancellationToken) =>
        {
            var week = await plans.ShownAsync(cancellationToken);
            return new WeekPlanResponse(
                [.. week.Days.Select(day => new DayResponse(day.StudyDay, BlocksOf(day.Blocks, day.Reasons)))],
                ReasonOf(week.Days.Any(day => day.Blocks.Count > 0) ? null : week.Plan.Empty ?? week.Plan.EmptyDay),
                week.Today.MasteryAvailable,
                week.Plan.Shortened,
                week.Today.QuestionPoolsAvailable,
                week.Plan.NotReady,
                GoalsOf(week.Today));
        });

        return app;
    }

    private static List<BlockResponse> BlocksOf(IReadOnlyList<DayBlock> blocks, IReadOnlyDictionary<Guid, BlockReason> reasons) =>
        [.. blocks.Select(entry => new BlockResponse(
            entry.Block.TopicId,
            entry.Block.Minutes,
            KindOf(entry.Block.Kind),
            entry.Id,
            entry.Done,
            entry.LearningGoalId,
            ReasonOf(reasons.GetValueOrDefault(entry.Id))))];

    private static ReasonResponse? ReasonOf(BlockReason? reason) => reason?.Kind switch
    {
        BlockReasonKind.Due => new ReasonResponse("due", null),
        BlockReasonKind.Weakness => new ReasonResponse("weakness", null),
        BlockReasonKind.New => new ReasonResponse("new", null),
        BlockReasonKind.Exam => new ReasonResponse("exam", reason.DaysToExam),
        BlockReasonKind.Continue => new ReasonResponse("continue", null),
        _ => null,
    };

    private static List<PlannedGoalResponse> GoalsOf(TodayPlanResult today) =>
        [.. today.Goals.Select(goal => new PlannedGoalResponse(
            goal.Id,
            goal.Name!,
            goal.ExamDate,
            TodayPlanner.DaysToExam(today.Plan.StudyDay, goal.ExamDate),
            today.Minutes.GetValueOrDefault(goal.Id),
            today.Overbooked.GetValueOrDefault(goal.Id) is { } overbooked ? new OverbookedResponse(CauseOf(overbooked.Cause), overbooked.TopicIds) : null))];

    private static string CauseOf(OverbookedCause cause) => cause switch
    {
        OverbookedCause.ExamTooClose => "examTooClose",
        _ => "budget",
    };

    private static string? ReasonOf(TodayPlanEmpty? empty) => empty switch
    {
        TodayPlanEmpty.NoTopics => "noTopics",
        TodayPlanEmpty.AllMastered => "allMastered",
        TodayPlanEmpty.QuestionsPending => "questionsPending",
        TodayPlanEmpty.ExamToday => "examToday",
        TodayPlanEmpty.ExamOver => "examOver",
        _ => null,
    };

    private static string KindOf(BlockKind kind) => kind switch
    {
        BlockKind.Review => "review",
        _ => "learn",
    };
}

// emptyReason is null while there are blocks, nextBlockId once none is open
internal sealed record TodayPlanResponse(
    DateOnly StudyDay,
    IReadOnlyList<BlockResponse> Blocks,
    string? EmptyReason,

    // false: LearningEngine didn't answer and weaker topics don't come first
    bool MasteryAvailable,

    // no learn time for them before the exam or in the next seven days
    IReadOnlyList<Guid> ShortenedTopicIds,

    // false: Assessment didn't answer and topics without questions may have blocks
    bool QuestionPoolsAvailable,
    IReadOnlyList<Guid> NotReadyTopicIds,
    string DailyGoal,
    Guid? NextBlockId,

    // the next exam of all goals, null while none lies ahead
    DateOnly? ExamDate,
    int? DaysToExam,
    IReadOnlyList<PlannedGoalResponse> LearningGoals,

    // the ones a review can take today, null while Flashcards doesn't answer
    int? DueCards,
    bool CardsAvailable);

// all days up to the last one with blocks
internal sealed record WeekPlanResponse(
    IReadOnlyList<DayResponse> Days,
    string? EmptyReason,
    bool MasteryAvailable,
    IReadOnlyList<Guid> ShortenedTopicIds,
    bool QuestionPoolsAvailable,
    IReadOnlyList<Guid> NotReadyTopicIds,
    IReadOnlyList<PlannedGoalResponse> LearningGoals);

internal sealed record DayResponse(DateOnly StudyDay, IReadOnlyList<BlockResponse> Blocks);

// the id stays the same for the same block on every call
internal sealed record BlockResponse(Guid TopicId, int Minutes, string Kind, Guid Id, bool Done, Guid LearningGoalId, ReasonResponse? Reason);

// daysToExam counts from the day of the block, only for exam
internal sealed record ReasonResponse(string Kind, int? DaysToExam);

// daysToExam is 0 on the exam day and null once it is over
internal sealed record PlannedGoalResponse(
    Guid Id,
    string Name,
    DateOnly? ExamDate,
    int? DaysToExam,

    // its share of today's budget, 0 when nothing is left for it
    int MinutesToday,

    // null while the time until the exam is enough
    OverbookedResponse? Overbooked);

// topicIds: new topics and weaknesses without learn time
internal sealed record OverbookedResponse(string Cause, IReadOnlyList<Guid> TopicIds);