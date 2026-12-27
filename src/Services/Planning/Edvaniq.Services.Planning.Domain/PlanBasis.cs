namespace Edvaniq.Services.Planning.Domain;

// #524: what a plan was worked out from, compared with the next one to find what changed
public sealed record PlanBasis(IReadOnlyList<int> Minutes, IReadOnlyList<GoalExam> Exams, IReadOnlyList<GoalTopic> Topics, DateTime ComparedAt)
{
    // what was deleted since, the ids are gone by then
    public IReadOnlyList<ChangeCause> Lost { get; init; } = [];

    // Sunday first, like DayOfWeek
    public static IReadOnlyList<int> MinutesOf(DailyBudget budget)
    {
        ArgumentNullException.ThrowIfNull(budget);
        return [.. Enum.GetValues<DayOfWeek>().Select(budget.MinutesOn)];
    }

    public PlanBasis WithoutGoal(Guid learningGoalId) => Exams.All(exam => exam.LearningGoalId != learningGoalId)
        ? this
        : this with
        {
            Exams = [.. Exams.Where(exam => exam.LearningGoalId != learningGoalId)],
            Topics = [.. Topics.Where(topic => topic.LearningGoalId != learningGoalId)],
            Lost = [.. Lost.Append(ChangeCause.Goals).Distinct()],
        };

    public PlanBasis WithoutTopics(IReadOnlyCollection<Guid> topicIds) => Topics.All(topic => !topicIds.Contains(topic.TopicId))
        ? this
        : this with
        {
            Topics = [.. Topics.Where(topic => !topicIds.Contains(topic.TopicId))],
            Lost = [.. Lost.Append(ChangeCause.Topics).Distinct()],
        };

    public bool Equals(PlanBasis? other) =>
        other is not null
        && ComparedAt == other.ComparedAt
        && Minutes.SequenceEqual(other.Minutes)
        && Exams.SequenceEqual(other.Exams)
        && Topics.SequenceEqual(other.Topics)
        && Lost.SequenceEqual(other.Lost);

    public override int GetHashCode() => HashCode.Combine(ComparedAt, Minutes.Count, Exams.Count, Topics.Count, Lost.Count);
}

public sealed record GoalExam(Guid LearningGoalId, DateOnly? ExamDay);

public sealed record GoalTopic(Guid LearningGoalId, Guid TopicId);