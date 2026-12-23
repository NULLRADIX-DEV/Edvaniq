using Edvaniq.Services.Flashcards.Domain;

namespace Edvaniq.Services.Flashcards.Application;

// Ratings of the current user's cards, the owner filter keeps everyone else's out.
public interface IAnswers
{
    Task<Card?> FindCardAsync(Guid cardId, CancellationToken cancellationToken);

    Task<bool> IsLearnableAsync(Guid cardId, CancellationToken cancellationToken);

    // The card's learning goal, null if this number can't be rated now.
    Task<Guid?> FindGoalAsync(Guid cardId, int number, CancellationToken cancellationToken);

    Task<Answer?> FindAsync(Guid cardId, int number, CancellationToken cancellationToken);

    void Add(Answer answer);

    // False if another request was first, then nothing of this one is stored.
    Task<bool> SaveAsync(CancellationToken cancellationToken);
}