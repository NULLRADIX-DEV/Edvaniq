namespace Edvaniq.Services.Planning.Application;

// #1317: how many cards the user learned, asked from Flashcards with their own token
public interface ILearnedCards
{
    // Null when Flashcards doesn't answer in time.
    Task<int?> InSessionsAsync(IReadOnlyCollection<Guid> sessionIds, CancellationToken cancellationToken);
}