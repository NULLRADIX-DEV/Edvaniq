using Edvaniq.BuildingBlocks.Contracts;

namespace Edvaniq.Services.Flashcards.Contracts;

// A user flagged a card, Assessment sends the same for questions, FlaggedAt is UTC
public sealed record ItemFlagged(
    string UserId,
    Guid ItemId,
    Guid TopicId,
    DateTime FlaggedAt) : IUserEvent;