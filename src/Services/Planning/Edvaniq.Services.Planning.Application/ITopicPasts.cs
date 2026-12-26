using Edvaniq.Services.Planning.Domain;

namespace Edvaniq.Services.Planning.Application;

// when the current user reviewed and first learned each topic, bonus reviews included
public interface ITopicPasts
{
    Task<IReadOnlyDictionary<Guid, TopicPast>> OfAllTopicsAsync(CancellationToken cancellationToken);
}