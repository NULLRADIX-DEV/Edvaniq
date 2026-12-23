using Edvaniq.Services.Planning.Domain;

namespace Edvaniq.Services.Planning.Application;

// All three give null when the other service doesn't answer in time.
public interface ICardSource
{
    // the user's due cards of all learning goals
    Task<DueCards?> DueAsync(CancellationToken cancellationToken);
}

public interface IMistakeSource
{
    // latest mistake first
    Task<IReadOnlyList<Mistake>?> OfGoalAsync(Guid learningGoalId, CancellationToken cancellationToken);
}

public interface IDecayedTopicSource
{
    Task<IReadOnlyList<Guid>?> OfGoalAsync(Guid learningGoalId, CancellationToken cancellationToken);
}

public sealed record Mistake(Guid QuestionId, Guid TopicId, bool SavedAsCard);