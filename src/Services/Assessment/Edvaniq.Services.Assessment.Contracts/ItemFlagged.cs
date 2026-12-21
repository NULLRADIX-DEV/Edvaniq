using Edvaniq.BuildingBlocks.Contracts;

namespace Edvaniq.Services.Assessment.Contracts;

// A user flagged a question, Flashcards sends the same for cards, FlaggedAt is UTC
public sealed record ItemFlagged(
    string UserId,
    Guid ItemId,
    Guid TopicId,
    DateTime FlaggedAt) : IUserEvent;