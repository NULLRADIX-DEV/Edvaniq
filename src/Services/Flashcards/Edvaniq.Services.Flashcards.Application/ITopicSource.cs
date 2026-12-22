namespace Edvaniq.Services.Flashcards.Application;

// Knowledge, asked with the user's own token.
public interface ITopicSource
{
    // Null for someone else's topic and for one that doesn't exist.
    Task<TopicState?> FindAsync(Guid topicId, CancellationToken cancellationToken);
}

// AsOf is the time right before the question, in UTC.
public sealed record TopicState(Guid TopicId, Guid LearningGoalId, bool Hidden, DateTime AsOf);

public sealed class TopicSourceUnavailableException(Exception inner) : Exception("Knowledge did not answer.", inner);