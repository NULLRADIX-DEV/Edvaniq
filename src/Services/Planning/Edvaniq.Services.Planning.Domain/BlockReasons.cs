namespace Edvaniq.Services.Planning.Domain;

// pure function, the reasons are in docs/architecture.md#grund-eines-blocks
public static class BlockReasons
{
    // standings null: LearningEngine didn't answer. Null when there is no honest reason.
    public static BlockReason? Of(DayBlock block, IReadOnlyDictionary<Guid, TopicStanding>? standings, DateOnly? examDay, DateOnly studyDay)
    {
        ArgumentNullException.ThrowIfNull(block);

        // a topic just learned isn't new any more, so a done block would get the wrong one
        if (block.Done || (standings is null && block.Block.Kind == BlockKind.Learn))
        {
            return null;
        }

        return PriorityRule.StageOf(block.Block, standings ?? new Dictionary<Guid, TopicStanding>()) switch
        {
            PriorityRule.Stage.Due => new BlockReason(BlockReasonKind.Due),
            PriorityRule.Stage.Weakness => new BlockReason(BlockReasonKind.Weakness),
            PriorityRule.Stage.New => new BlockReason(BlockReasonKind.New),
            PriorityRule.Stage.Rest => IsExamNear(examDay, studyDay)
                ? new BlockReason(BlockReasonKind.Exam, TodayPlanner.DaysToExam(studyDay, examDay))
                : new BlockReason(BlockReasonKind.Continue),
            _ => null,
        };
    }

    // of a kept block, an exam that moved away is no reason any more
    public static BlockReason? Of(BlockReasonKind? kept, DateOnly? examDay, DateOnly studyDay) => kept switch
    {
        null => null,
        BlockReasonKind.Exam => IsExamNear(examDay, studyDay) ? new BlockReason(BlockReasonKind.Exam, TodayPlanner.DaysToExam(studyDay, examDay)) : null,
        { } kind => new BlockReason(kind),
    };

    // near once the exam makes the goal count twice in the rule
    internal static bool IsExamNear(DateOnly? examDay, DateOnly studyDay) =>
        examDay > studyDay
        && BudgetSplit.Weight(new GoalToShare(Guid.Empty, examDay), studyDay) >= 2 * BudgetSplit.Weight(new GoalToShare(Guid.Empty, null), studyDay);
}

// DaysToExam counts from the study day of the block, only set for Exam
public sealed record BlockReason(BlockReasonKind Kind, int? DaysToExam = null);

public enum BlockReasonKind
{
    Due,
    Weakness,
    New,
    Exam,

    // introduced, no weakness and no exam soon
    Continue,
}