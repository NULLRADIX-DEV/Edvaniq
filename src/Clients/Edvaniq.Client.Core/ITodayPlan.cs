namespace Edvaniq.Client.Core;

// Today's plan of the user from Planning, through the web host. Planning only knows topic ids, the names come from
// Knowledge.
public interface ITodayPlan
{
    Task<CallOutcome<TodayPlan>> GetAsync(CancellationToken cancellationToken = default);
}

// Empty stays null for a reason this client doesn't know yet
public sealed record TodayPlan(
    DateOnly StudyDay,
    IReadOnlyList<PlanBlock> Blocks,
    PlanEmpty? Empty,
    bool MasteryAvailable,
    IReadOnlyList<Guid> ShortenedTopicIds,
    IReadOnlyList<Guid> NotReadyTopicIds,
    DailyGoal DailyGoal = DailyGoal.None,
    Guid? NextBlockId = null)
{
    public IReadOnlyList<PlanGoal> Goals { get; init; } = [];

    public bool CardsAvailable { get; init; } = true;
}

// Planning counts the days, 0 on the exam day and null once it is over
public sealed record PlanGoal(Guid Id, string Name, DateOnly? ExamDate = null, int? DaysToExam = null);

// Kind null when unknown, Done once its session ended today, Id starts a session
public sealed record PlanBlock(Guid TopicId, int Minutes, BlockKind? Kind, bool Done = false, Guid? Id = null, Guid? LearningGoalId = null)
{
    // null for a done block and for a reason this client doesn't know yet
    public BlockReason? Reason { get; init; }
}

// DaysToExam counts from the day of the block, only for Exam
public sealed record BlockReason(BlockReasonKind Kind, int? DaysToExam = null);

public enum BlockReasonKind
{
    Due,
    Weakness,
    New,
    Exam,
    Continue,
}

// None on a day without blocks, and for a state this client doesn't know yet.
public enum DailyGoal
{
    None,
    Open,
    Reached,
}

public enum BlockKind
{
    Learn,
    Review,
}

public enum PlanEmpty
{
    NoTopics,
    QuestionsPending,
    AllMastered,
    ExamToday,
    ExamOver,
}