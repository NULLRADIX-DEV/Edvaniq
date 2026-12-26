using Edvaniq.Services.Flashcards.Domain;

namespace Edvaniq.Services.Flashcards.Application;

// The cards of the current user, the owner filter keeps everyone else's out.
public interface ICards
{
    // Null for a flagged card too.
    Task<Card?> FindAsync(Guid id, CancellationToken cancellationToken);

    // Across all learning goals, only topics with a due card.
    Task<IReadOnlyList<DueTopic>> CountDueAsync(CancellationToken cancellationToken);

    // Suspended and flagged cards count too, a deleted topic can take them all.
    Task<IReadOnlyList<OwnCards>> CountOwnAsync(CancellationToken cancellationToken);

    // The oldest of the user's own cards whose topic is gone, and how many there are.
    Task<CardsWithoutTopic> WithoutTopicAsync(int limit, CancellationToken cancellationToken);

    // Gives all of them the topic, they keep their history. Zero if there are none.
    Task<AssignedCards> AssignWithoutTopicAsync(TopicState topic, CancellationToken cancellationToken);

    // The cards CountDueAsync counts, minus those of the goals to leave out. No topics means all of them.
    Task<IReadOnlyList<DueCard>> FindDueAsync(
        DateOnly studyDay, IReadOnlyCollection<Guid> topicIds, IReadOnlyCollection<Guid> withoutGoals, CancellationToken cancellationToken);

    // In the order of the ids, without cards that are no longer due.
    Task<IReadOnlyList<Card>> LoadDueAsync(DateOnly studyDay, IReadOnlyList<Guid> ids, CancellationToken cancellationToken);

    // Only for today, counts every rating.
    Task<ReviewsDone> CountReviewsAsync(DateOnly today, CancellationToken cancellationToken);

    // The user's cards rated in these sessions, due again or not.
    Task<IReadOnlySet<Guid>> FindRatedInAsync(IReadOnlyCollection<Guid> sessionIds, CancellationToken cancellationToken);

    // LearningEngine drops the ratings of a deleted topic, they are no reviews here either.
    Task<LearnedCards> CountLearnedAsync(IReadOnlyCollection<Guid> sessionIds, CancellationToken cancellationToken);

    // Stores the card or both directions, plus what Knowledge just said about the topic.
    Task<AddedCards> AddAsync(TopicState topic, CardText text, CancellationToken cancellationToken);

    // One card per question, a second save gives the first one back.
    Task<SavedMistake> SaveMistakeAsync(AnsweredQuestion question, CancellationToken cancellationToken);

    // Null if the user has no such card, a flagged one counts.
    Task<Guid?> TopicOfAsync(Guid id, CancellationToken cancellationToken);

    // Only this card, never its other direction. Null keeps the topic or the explanation.
    Task<EditedCard> EditAsync(Guid id, CardText text, string? explanation, TopicState? topic, CancellationToken cancellationToken);

    // Null if the user has no such card, repeating it changes nothing.
    Task<Card?> SetSuspendedAsync(Guid id, bool suspended, CancellationToken cancellationToken);

    // False if the user has no such card.
    Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken);
}

// NewCards are the due ones without a history.
public sealed record DueTopic(Guid LearningGoalId, Guid TopicId, int DueCards, int NewCards);

// Cards counts each card once, Reviews every rating.
public sealed record LearnedCards(int Cards, int Reviews, DateTime? LastReviewedAt);

public sealed record OwnCards(Guid TopicId, int Count);

public sealed record CardsWithoutTopic(int Count, IReadOnlyList<Card> Cards);

public sealed record AssignedCards(int Count, TopicError? Error);

public enum MistakeOutcome
{
    Saved,
    AlreadySaved,

    // The document or the user is gone, the card would outlive them.
    NotFound,
    Flagged,

    // By the team, after the user flagged the card.
    Removed,
    TooLong,
}

public sealed record SavedMistake(MistakeOutcome Outcome, Card? Card = null);

// Why a topic takes no card.
public enum TopicError
{
    NotFound,
    Hidden,
}

// Without a card and an error the user has no such card.
public sealed record EditedCard(Card? Card, TopicError? Error);

public sealed record AddedCards(IReadOnlyList<Card> Cards, TopicError? Error)
{
    public static AddedCards Fail(TopicError error) => new([], error);
}