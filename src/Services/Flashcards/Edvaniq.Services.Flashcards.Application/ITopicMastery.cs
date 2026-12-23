namespace Edvaniq.Services.Flashcards.Application;

// LearningEngine, asked with the user's own token.
public interface ITopicMastery
{
    // By topic, null when LearningEngine doesn't answer.
    Task<IReadOnlyDictionary<Guid, int>?> FindAsync(CancellationToken cancellationToken);
}