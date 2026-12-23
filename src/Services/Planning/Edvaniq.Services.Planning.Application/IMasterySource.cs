using Edvaniq.Services.Planning.Domain;

namespace Edvaniq.Services.Planning.Application;

// The mastery and state of the current user's topics, asked from LearningEngine (rule 6: Planning never listens to it).
// Infrastructure implements it with the caller's own token.
public interface IMasterySource
{
    // per topic id, null when LearningEngine can't be asked
    Task<IReadOnlyDictionary<Guid, TopicStanding>?> OfAllTopicsAsync(CancellationToken cancellationToken);
}