using Edvaniq.Services.Flashcards.Domain;

namespace Edvaniq.Services.Flashcards.Application;

// The cards of the current user, the owner filter keeps everyone else's out.
public interface ICards
{
    // Null for a flagged card too.
    Task<Card?> FindAsync(Guid id, CancellationToken cancellationToken);

    // Stores the card or both directions, plus what Knowledge just said about the topic.
    Task<AddedCards> AddAsync(TopicState topic, CardText text, CancellationToken cancellationToken);

    // Null if the user has no such card, a flagged one counts.
    Task<Guid?> TopicOfAsync(Guid id, CancellationToken cancellationToken);

    // Only this card, never its other direction. Without a topic it stays where it is.
    Task<EditedCard> EditAsync(Guid id, CardText text, TopicState? topic, CancellationToken cancellationToken);

    // Null if the user has no such card, repeating it changes nothing.
    Task<Card?> SetSuspendedAsync(Guid id, bool suspended, CancellationToken cancellationToken);

    // False if the user has no such card.
    Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken);
}

// Why a topic takes no card.
public enum TopicError
{
    NotFound,
    Hidden,
}

// Without a card and an error the user has no such card.
public sealed record EditedCard(Card? Card, TopicError? Error);

public sealed record AddedCards(IReadOnlyList<Card> Cards, TopicError? Error)
{
    public static AddedCards Fail(TopicError error) => new([], error);
}