using Edvaniq.Services.Flashcards.Domain;

namespace Edvaniq.Services.Flashcards.Application;

// The cards of the current user, the owner filter keeps everyone else's out.
public interface ICards
{
    // Null for a flagged card too.
    Task<Card?> FindAsync(Guid id, CancellationToken cancellationToken);

    // Stores the card or both directions, plus what Knowledge just said about the topic.
    Task<AddedCards> AddAsync(TopicState topic, CardText text, CancellationToken cancellationToken);
}

public enum AddCardError
{
    TopicNotFound,
    TopicHidden,
}

public sealed record AddedCards(IReadOnlyList<Card> Cards, AddCardError? Error)
{
    public static AddedCards Fail(AddCardError error) => new([], error);
}