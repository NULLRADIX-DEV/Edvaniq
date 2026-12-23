namespace Edvaniq.Client.Core;

// The days from today on as Planning plans them (#379), through the web host. Day 0 is today's plan.
public interface IWeekPlan
{
    Task<CallOutcome<WeekPlan>> GetAsync(CancellationToken cancellationToken = default);
}

// Days end with the last one that has blocks. Empty is set only while none has any.
public sealed record WeekPlan(
    IReadOnlyList<PlanDay> Days,
    PlanEmpty? Empty,
    bool MasteryAvailable,
    IReadOnlyList<Guid> ShortenedTopicIds,
    IReadOnlyList<Guid> NotReadyTopicIds)
{
    public IReadOnlyList<PlanGoal> Goals { get; init; } = [];
}

public sealed record PlanDay(DateOnly StudyDay, IReadOnlyList<PlanBlock> Blocks);