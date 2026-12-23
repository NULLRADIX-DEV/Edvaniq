namespace Edvaniq.Services.Planning.Domain;

// what of the candidates makes it into today
public static class TodayPick
{
    // the rule picks nothing below one step, there whole blocks still fill a short day or its rest
    public static IReadOnlyList<PickedBlock> Of(
        IReadOnlyCollection<GoalCandidates> goals, IReadOnlyDictionary<Guid, TopicStanding> standings, int budgetMinutes, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(goals);
        if (budgetMinutes >= StudyPlanner.Step)
        {
            return PriorityRule.Pick(goals, standings, budgetMinutes, today);
        }

        var left = goals.ToDictionary(goal => goal.Day.LearningGoalId, goal => goal.Day.Minutes);
        var picked = new List<PickedBlock>();
        foreach (var entry in goals
            .SelectMany(goal => goal.Day.Fresh.Select(block => new PickedBlock(goal.Day.LearningGoalId, block)))
            .OrderBy(entry => DayBlocks.PlaceOf(entry.Block)))
        {
            if (entry.Block.Minutes <= Math.Min(budgetMinutes, left[entry.LearningGoalId]))
            {
                picked.Add(entry);
                budgetMinutes -= entry.Block.Minutes;
                left[entry.LearningGoalId] -= entry.Block.Minutes;
            }
        }

        return picked;
    }
}