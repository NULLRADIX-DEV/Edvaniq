using Edvaniq.Services.Flashcards.Domain;

namespace Edvaniq.Services.Flashcards.Application;

// The cards of the current user, the owner filter keeps everyone else's out.
public interface ICards
{
    Task<Card?> FindAsync(Guid id, CancellationToken cancellationToken);
}