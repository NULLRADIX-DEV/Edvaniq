using Edvaniq.Services.Content.Domain;

namespace Edvaniq.Services.Content.Application;

public interface ICardRequests
{
    Task<CardRequest?> FindAsync(Guid topicId, CancellationToken cancellationToken);

    // Starts a round with the material Knowledge names now, or gives back the running one.
    // Quota, budget and a paused AI never stop the demo
    Task<CardRequestOutcome> RequestAsync(Guid topicId, CancellationToken cancellationToken);
}

public sealed record CardRequestOutcome(CardRequestResult Result, CardRequest? Request = null);

public enum CardRequestResult
{
    Started,
    Running,

    TopicNotFound,

    NoMaterial,

    AiPaused,
    BudgetUsedUp,
    QuotaUsedUp,
}

// The fronts of a topic's generated cards, newest first
public interface ICardFronts
{
    Task<IReadOnlyList<string>> OfTopicAsync(Guid topicId, CancellationToken cancellationToken);
}

public sealed class CardFrontsUnavailableException(Exception innerException)
    : Exception("Flashcards could not be asked for the cards of the topic.", innerException);