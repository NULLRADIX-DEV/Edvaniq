namespace Edvaniq.Services.Planning.Domain;

// Whether the day's goal is reached (docs/spec/glossary.md#tagesziel).
public enum DailyGoalState
{
    // No blocks today, so there is nothing to reach.
    None,

    Open,

    Reached,
}

public static class DailyGoal
{
    // the blocks of one study day as the plan shows them, an empty plan is never open
    public static DailyGoalState Of(IReadOnlyList<DayBlock> blocks)
    {
        ArgumentNullException.ThrowIfNull(blocks);
        if (blocks.Count == 0)
        {
            return DailyGoalState.None;
        }

        return blocks.All(block => block.Done) ? DailyGoalState.Reached : DailyGoalState.Open;
    }
}