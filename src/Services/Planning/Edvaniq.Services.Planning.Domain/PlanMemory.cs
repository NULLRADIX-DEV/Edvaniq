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
        Days = [.. plan.Days.Select(day => new PlannedDay(day.StudyDay, day.FreeMinutes))];
        Version++;
    }

    // a plan worked out in the same moment has to start over
    public void Touch() => Version++;

    public void Forget(Guid learningGoalId)
    {
        Goals = [.. Goals.Where(goal => goal.LearningGoalId != learningGoalId)];
        Version++;
    }
}

public sealed record PlannedDay(DateOnly StudyDay, int FreeMinutes);