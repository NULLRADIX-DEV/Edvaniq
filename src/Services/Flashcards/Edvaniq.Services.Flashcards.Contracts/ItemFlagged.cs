using Edvaniq.BuildingBlocks.Contracts;

namespace Edvaniq.Services.Flashcards.Contracts;

// A flag or its release by the team, with ResetAt no report but a card that starts over
public sealed record ItemFlagged(
    string UserId,
    Guid ItemId,
    Guid TopicId,
    DateTime FlaggedAt,
    DateTime? ReleasedAt = null,
    DateTime? ResetAt = null) : IUserEvent;