using System.Text.Json.Serialization;

namespace Edvaniq.Services.Planning.Domain;

// #524: why the plan looks different, shown until the study day ends
public sealed record PlanChange(DateOnly StudyDay, IReadOnlyList<ChangeCause> Causes, IReadOnlyList<Guid> MoreTimeTopicIds)
{
    // null once nothing is left to say
    public PlanChange? WithoutTopics(Func<Guid, bool> gone)
    {
        List<Guid> topics = [.. MoreTimeTopicIds.Where(topic => !gone(topic))];
        List<ChangeCause> causes = [.. Causes.Where(cause => cause != ChangeCause.Mastery || topics.Count > 0)];
        return causes.Count == 0 ? null : this with { Causes = causes, MoreTimeTopicIds = topics };
    }

    public bool Equals(PlanChange? other) =>
        other is not null
        && StudyDay == other.StudyDay
        && Causes.SequenceEqual(other.Causes)
        && MoreTimeTopicIds.SequenceEqual(other.MoreTimeTopicIds);

    public override int GetHashCode() => HashCode.Combine(StudyDay, Causes.Count, MoreTimeTopicIds.Count);
}

// the first one wins, the app shows a single line
[JsonConverter(typeof(JsonStringEnumConverter<ChangeCause>))]
public enum ChangeCause
{
    ExamDate,
    Goals,
    BudgetLowered,
    Budget,
    Topics,
    Mastery,
}