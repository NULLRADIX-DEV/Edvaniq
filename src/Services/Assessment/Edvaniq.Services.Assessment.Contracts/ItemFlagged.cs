using Edvaniq.BuildingBlocks.Contracts;

namespace Edvaniq.Services.Assessment.Contracts;

// A user flagged a question or the team released it again, Flashcards sends the same for cards
public sealed record ItemFlagged(
    string UserId,
    Guid ItemId,
    Guid TopicId,
    DateTime FlaggedAt,
    DateTime? ReleasedAt = null) : IUserEvent;