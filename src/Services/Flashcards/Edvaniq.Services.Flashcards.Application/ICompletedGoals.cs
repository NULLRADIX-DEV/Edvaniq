namespace Edvaniq.Services.Flashcards.Application;

// The learning goals the user ended in Planning, asked with the user's own token.
public interface ICompletedGoals
{
    // Null when Planning doesn't answer.
    Task<IReadOnlyCollection<Guid>?> FindAsync(CancellationToken cancellationToken);
}