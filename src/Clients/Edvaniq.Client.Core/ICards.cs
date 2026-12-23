namespace Edvaniq.Client.Core;

// Flashcards the user keeps, stored in Flashcards
public interface ICards
{
    // Rejected comes with the reason in Value.Refusal, NotFound is an answer or question that's gone
    Task<CallOutcome<SavedCard>> SaveAnswerAsync(Guid answerId, CancellationToken cancellationToken = default);
}

public sealed record SavedCard(bool AlreadySaved = false, CardRefusal Refusal = CardRefusal.None);

// The code of a 409 from Flashcards, Other is one the client doesn't know
public enum CardRefusal
{
    None,
    NotWrong,
    Flagged,
    TooLong,
    Removed,
    Other,
}