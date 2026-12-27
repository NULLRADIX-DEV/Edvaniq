using Edvaniq.Services.Planning.Domain;

namespace Edvaniq.Services.Planning.Application;

// #1317: the cards the user learned, asked from Flashcards with their own token
public interface ILearnedCards
{
    // Null when Flashcards doesn't answer in time.
    Task<LearnedCards?> InSessionsAsync(IReadOnlyCollection<Guid> sessionIds, CancellationToken cancellationToken);
}