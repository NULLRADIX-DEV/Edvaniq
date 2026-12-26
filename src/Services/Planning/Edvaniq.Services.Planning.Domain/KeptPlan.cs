namespace Edvaniq.Services.Planning.Domain;

// what stays of a user's plan between two calls (#524), Version 0 means nothing is stored yet
public sealed record KeptPlan(int Version, IReadOnlyList<KeptGoal> Goals, IReadOnlyList<KeptDay> Days)
{
    public static KeptPlan None { get; } = new(0, [], []);

    // only known until the first plan of a new study day is stored
    public IReadOnlyList<PastDay> Past { get; init; } = [];

    public bool SaysTheSameAs(KeptPlan other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return Goals.SequenceEqual(other.Goals)
            && Days.Select(day => (day.StudyDay, day.FreeMinutes)).SequenceEqual(other.Days.Select(day => (day.StudyDay, day.FreeMinutes)))
            && Days.Zip(other.Days).All(pair => pair.First.Blocks.SequenceEqual(pair.Second.Blocks));
    }
}

// ReplannedFor is the exam day today and tomorrow were already planned again for
public sealed record KeptGoal(Guid LearningGoalId, DateOnly Since, DateOnly? ReplannedFor = null);

// FreeMinutes is what the planner couldn't fill
public sealed record KeptDay(DateOnly StudyDay, int FreeMinutes, IReadOnlyList<KeptBlock> Blocks);

// a day that is over, with the goals it had blocks of and whether any session began
public sealed record PastDay(DateOnly StudyDay, IReadOnlySet<Guid> LearningGoalIds, bool Learned);

// Reason is why the block came into the plan, whatever happened since
public sealed record KeptBlock(Guid Id, Guid LearningGoalId, Block Block, BlockReasonKind? Reason);