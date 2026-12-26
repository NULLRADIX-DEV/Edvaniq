using Edvaniq.BuildingBlocks.Contracts;

namespace Edvaniq.Services.Assessment.Contracts;

// One answered question, its fields are explained in docs/spec/events.md#lern-nachweis
public sealed record AnswerRecorded(
    int Version,
    string UserId,
    Guid TopicId,
    Guid ItemId,
    Guid? SessionId,
    Guid AnswerId,
    bool Correct,
    int? Difficulty,
    int ResponseTimeMs,
    int? Confidence,
    Mode Source,
    DateTime AnsweredAt) : IUserEvent
{
    public const int CurrentVersion = 1;
}