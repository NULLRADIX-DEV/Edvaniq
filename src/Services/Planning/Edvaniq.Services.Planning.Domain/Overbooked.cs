namespace Edvaniq.Services.Planning.Domain;

public enum OverbookedCause
{
    // more minutes a day would help
    Budget,

    ExamTooClose,
}

// new topics and weaknesses without a learn block, none when only the minutes per topic are too few
public sealed record Overbooked(OverbookedCause Cause, IReadOnlyList<Guid> TopicIds);