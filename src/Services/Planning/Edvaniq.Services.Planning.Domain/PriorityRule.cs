namespace Edvaniq.Services.Planning.Domain;

// pure function, the rules are in docs/architecture.md#prioritätsregel
public static class PriorityRule
{
    // the order here is the order of the day
    internal enum Stage
    {
        Due,
        Weakness,
        New,
        Rest,
    }

    public static IReadOnlyList<PickedBlock> Pick(
        IReadOnlyCollection<GoalCandidates> goals,
        IReadOnlyDictionary<Guid, TopicStanding> standings,
        int budgetMinutes,
        DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(goals);
        ArgumentNullException.ThrowIfNull(standings);

        var left = new Dictionary<Guid, int>();
        foreach (var goal in goals)
        {
            if (!left.TryAdd(goal.Day.LearningGoalId, goal.Day.Minutes))
            {
                throw new ArgumentException($"Learning goal {goal.Day.LearningGoalId} is in the list twice.", nameof(goals));
            }
        }

        var picked = new List<PickedBlock>();
        if (budgetMinutes < StudyPlanner.Step)
        {
            return picked;
        }

        foreach (var (learningGoalId, block) in InOrder(goals, standings, today))
        {
            // a full share only stops its own goal, the next one may still have room
            var minutes = Fitting(block, Math.Min(budgetMinutes, left[learningGoalId]));
            if (minutes > 0)
            {
                picked.Add(new PickedBlock(learningGoalId, block with { Minutes = minutes }));
                budgetMinutes -= minutes;
                left[learningGoalId] -= minutes;
            }
        }

        return picked;
    }

    private static IEnumerable<PickedBlock> InOrder(
        IReadOnlyCollection<GoalCandidates> goals, IReadOnlyDictionary<Guid, TopicStanding> standings, DateOnly today) =>
        goals
            .Where(goal => goal.ExamDay is null || goal.ExamDay > today)
            .SelectMany(goal => goal.Day.Fresh.Select(block => (Goal: goal, Block: block, Stage: StageOf(block, standings))))
            .OrderBy(entry => entry.Stage)
            .ThenByDescending(entry => entry.Stage is Stage.Weakness or Stage.Rest ? Urgency(entry.Goal, standings[entry.Block.TopicId], today) : 0)
            .ThenBy(entry => entry.Goal.ExamDay ?? DateOnly.MaxValue)
            .ThenBy(entry => entry.Goal.Day.LearningGoalId)
            .ThenBy(entry => PlaceOf(entry.Block, entry.Goal.Day.Fresh))
            .Select(entry => new PickedBlock(entry.Goal.Day.LearningGoalId, entry.Block));

    internal static Stage StageOf(Block block, IReadOnlyDictionary<Guid, TopicStanding> standings) =>
        block.Kind == BlockKind.Review ? Stage.Due
        : TodayPlanner.IsNew(block.TopicId, standings) ? Stage.New
        : standings[block.TopicId].State == TopicState.Weakness ? Stage.Weakness
        : Stage.Rest;

    private static long Urgency(GoalCandidates goal, TopicStanding standing, DateOnly today) =>
        (100 - Math.Clamp(standing.Mastery, 0, 100)) * BudgetSplit.Weight(new GoalToShare(goal.Day.LearningGoalId, goal.ExamDay), today);

    // the topic's first block of that kind, keeps two blocks of one topic together
    private static int PlaceOf(Block block, IReadOnlyList<Block> blocks) =>
        blocks.TakeWhile(other => other.TopicId != block.TopicId || other.Kind != block.Kind).Count();

    // 0 when it doesn't fit, only learn blocks get shorter
    private static int Fitting(Block block, int room) =>
        block.Minutes <= room ? block.Minutes
        : block.Kind == BlockKind.Learn && room >= StudyPlanner.Step ? room
        : 0;
}

// the blocks a goal could have today, in the order of the material
public sealed record GoalCandidates(GoalDay Day, DateOnly? ExamDay);

public sealed record PickedBlock(Guid LearningGoalId, Block Block);