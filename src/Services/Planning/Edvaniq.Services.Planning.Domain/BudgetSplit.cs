namespace Edvaniq.Services.Planning.Domain;

// pure function, rule and examples are in docs/architecture.md#tagesbudget-verteilen
public static class BudgetSplit
{
    // an exam this many days away counts twice as much as no exam
    public const int DoubleWeightDays = 7;

    // whole thousandths keep the result the same on every machine
    private const int NoExamWeight = 1000;

    public static IReadOnlyDictionary<Guid, int> Of(IReadOnlyCollection<GoalToShare> goals, int minutes, DateOnly studyDay)
    {
        ArgumentNullException.ThrowIfNull(goals);
        ArgumentOutOfRangeException.ThrowIfNegative(minutes);

        var shares = new Dictionary<Guid, int>();
        foreach (var goal in goals)
        {
            if (!shares.TryAdd(goal.LearningGoalId, 0))
            {
                throw new ArgumentException($"Learning goal {goal.LearningGoalId} is in the list twice.", nameof(goals));
            }
        }

        // the exam day is no study day in StudyPlanner either
        var sharing = goals
            .Where(goal => !goal.IsCompleted && (goal.ExamDay is null || goal.ExamDay > studyDay))
            .OrderBy(goal => goal.ExamDay ?? DateOnly.MaxValue)
            .ThenBy(goal => goal.ExamDay is null)
            .ThenBy(goal => goal.LearningGoalId)
            .ToList();
        if (sharing.Count == 0)
        {
            return shares;
        }

        var steps = minutes / StudyPlanner.Step;
        foreach (var goal in sharing.Take(steps))
        {
            shares[goal.LearningGoalId] = StudyPlanner.Step;
        }

        var open = Math.Max(0, steps - sharing.Count);
        var weights = sharing.Select(goal => Weight(goal, studyDay)).ToList();
        var sum = weights.Sum();
        var extra = weights.Select(weight => open * weight / sum).ToList();
        var left = (int)(open - extra.Sum());
        foreach (var i in Enumerable.Range(0, sharing.Count).OrderByDescending(i => open * weights[i] % sum).ThenBy(i => i).Take(left))
        {
            extra[i]++;
        }

        for (var i = 0; i < sharing.Count; i++)
        {
            shares[sharing[i].LearningGoalId] += (int)extra[i] * StudyPlanner.Step;
        }

        shares[sharing[0].LearningGoalId] += minutes % StudyPlanner.Step;
        return shares;
    }

    internal static long Weight(GoalToShare goal, DateOnly studyDay) =>
        goal.ExamDay is { } exam
            ? NoExamWeight + (NoExamWeight * DoubleWeightDays / (exam.DayNumber - studyDay.DayNumber))
            : NoExamWeight;
}

public sealed record GoalToShare(Guid LearningGoalId, DateOnly? ExamDay, bool IsCompleted = false);