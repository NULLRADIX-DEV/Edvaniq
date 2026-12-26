using Edvaniq.BuildingBlocks.Domain;

namespace Edvaniq.Services.Planning.Domain;

// what the planner has to know about the plan it kept, next to the blocks (#524)
public sealed class PlanMemory : IOwnedByUser
{
    private PlanMemory(string ownerId) => OwnerId = ownerId;

    public string OwnerId { get; private set; }

    public int Version { get; private set; }

    public IReadOnlyList<KeptGoal> Goals { get; private set; } = [];

    public IReadOnlyList<PlannedDay> Days { get; private set; } = [];

    // the first of Days, the database can't look into them
    public DateOnly? OldestDay { get; private set; }

    public static PlanMemory Create(string ownerId, KeptPlan plan)
    {
        ArgumentException.ThrowIfNullOrEmpty(ownerId);
        var memory = new PlanMemory(ownerId);
        memory.Update(plan);
        return memory;
    }

    public void Update(KeptPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        Goals = plan.Goals;
        Remember([.. plan.Days.Select(day => new PlannedDay(day.StudyDay, day.FreeMinutes))]);
    }

    public void ForgetBefore(DateOnly studyDay) => Remember([.. Days.Where(day => day.StudyDay >= studyDay)]);

    // a plan worked out in the same moment has to start over
    public void Touch() => Version++;

    public void Forget(Guid learningGoalId)
    {
        Goals = [.. Goals.Where(goal => goal.LearningGoalId != learningGoalId)];
        Version++;
    }

    private void Remember(List<PlannedDay> days)
    {
        Days = days;
        OldestDay = days.Count == 0 ? null : days.Min(day => day.StudyDay);
        Version++;
    }
}

public sealed record PlannedDay(DateOnly StudyDay, int FreeMinutes);