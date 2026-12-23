using Edvaniq.BuildingBlocks.Contracts;

namespace Edvaniq.Services.Flashcards.Contracts;

// A user flagged a card or the team released it again, Assessment sends the same for questions
public sealed record ItemFlagged(
    string UserId,
    Guid ItemId,
    Guid TopicId,
    DateTime FlaggedAt,
    DateTime? ReleasedAt = null) : IUserEvent;