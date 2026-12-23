namespace Edvaniq.Services.LearningEngine.Application;

// The current user's ratings of their own topics
public interface ISelfAssessments
{
    // Every visible topic, rated or not, ordered by id
    Task<IReadOnlyList<AssessedTopic>> ListAsync(Guid? learningGoalId, CancellationToken cancellationToken);

    // Leaves locked topics as they are and names the ids the user has no topic for
    Task<SelfAssessmentsSaved> SaveAsync(IReadOnlyDictionary<Guid, int> ratings, CancellationToken cancellationToken);
}

// Locked once the topic has its first answer
public sealed record AssessedTopic(Guid TopicId, int? Rating, bool Locked);

public sealed record SelfAssessmentsSaved(IReadOnlyList<AssessedTopic> Topics, IReadOnlyList<Guid> UnknownTopicIds);