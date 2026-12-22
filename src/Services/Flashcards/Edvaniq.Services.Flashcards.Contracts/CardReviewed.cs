using Edvaniq.BuildingBlocks.Contracts;

namespace Edvaniq.Services.Flashcards.Contracts;

// The learning record of a card, like AnswerRecorded (docs/spec/events.md#lern-nachweis).
public sealed record CardReviewed(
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
    DateTime AnsweredAt,
    CardRating Rating) : IUserEvent
{
    public const int CurrentVersion = 1;
}