using Edvaniq.Services.Flashcards.Domain;

namespace Edvaniq.Services.Flashcards.Application;

// The current user's cards, tracked for flagging
public interface IFlaggedCards
{
    // The card and its other direction, empty if the user has no such card
    Task<IReadOnlyList<Card>> FindBothDirectionsAsync(Guid id, CancellationToken cancellationToken);

    // When the team last released these cards, only the released ones
    Task<IReadOnlyDictionary<Guid, DateTime>> LastReleasesAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken);

    // False if one of the cards changed meanwhile, nothing is stored then
    Task<bool> SaveAsync(CancellationToken cancellationToken);
}