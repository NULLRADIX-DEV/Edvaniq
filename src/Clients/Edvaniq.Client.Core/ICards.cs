namespace Edvaniq.Client.Core;

// Flashcards the user keeps, stored in Flashcards
public interface ICards
{
    // Rejected comes with the reason in Value.Refusal, NotFound is an answer or question that's gone
    Task<CallOutcome<SavedCard>> SaveAnswerAsync(Guid answerId, CancellationToken cancellationToken = default);

    // Only topics with cards, also ones Knowledge no longer has
    Task<CallOutcome<IReadOnlyList<TopicCardCount>>> CountAsync(CancellationToken cancellationToken = default);

    // #1220: only cards the user wrote, suspended ones included
    Task<CallOutcome<IReadOnlyList<OwnCardsOfTopic>>> CountOwnAsync(CancellationToken cancellationToken = default);

    // Oldest first and without subtopics, cursor is NextCursor of the page before
    Task<CallOutcome<CardPage>> PageAsync(Guid topicId, string? origin = null, string? cursor = null, CancellationToken cancellationToken = default);

    // A card studied both ways goes with its other direction
    Task<CallOutcome<bool>> FlagAsync(Guid cardId, ReportReason? reason, CancellationToken cancellationToken = default);

    // #443: without a limit the daily budget decides how many come
    Task<CallOutcome<TodaysCards>> ListTodayAsync(Guid? topicId = null, int? limit = null, CancellationToken cancellationToken = default);

    // #459: what is left of the cards in a session's review
    Task<CallOutcome<TodaysCards>> ListForReviewAsync(ReviewCards cards, CancellationToken cancellationToken = default);

    // The same number counts once. Rejected: it did long ago. NotFound: the card is gone.
    Task<CallOutcome<ReviewedCard>> ReviewAsync(CardReview review, CancellationToken cancellationToken = default);

    // The user's own cards whose topic is gone, only the oldest come along
    Task<CallOutcome<CardsWithoutTopic>> WithoutTopicAsync(CancellationToken cancellationToken = default);

    // Every card without a topic, also those that didn't come along
    Task<CallOutcome<MovedCards>> AssignAllAsync(Guid topicId, CancellationToken cancellationToken = default);

    // Rejected comes with the reason in Value.Refusal
    Task<CallOutcome<MovedCards>> MoveAsync(CardInfo card, Guid topicId, CancellationToken cancellationToken = default);

    // A lost answer may stand for a saved card. Rejected names a topic or fields.
    Task<CallOutcome<CreatedCards>> CreateAsync(NewCard card, CancellationToken cancellationToken = default);

    // Rejected names the fields of CardFields
    Task<CallOutcome<CardInfo>> EditAsync(Guid cardId, EditedCard card, CancellationToken cancellationToken = default);

    Task<CallOutcome<CardInfo>> SuspendAsync(Guid cardId, bool suspended, CancellationToken cancellationToken = default);

    // Its other direction stays
    Task<CallOutcome<bool>> DeleteAsync(Guid cardId, CancellationToken cancellationToken = default);
}

// Another front or back starts the history anew. Null leaves the explanation, empty removes it.
public sealed record EditedCard(string Front, string Back, string? Explanation = null);

public sealed record NewCard(Guid TopicId, string Front, string Back, bool BothDirections = false);

// Two for both directions
public sealed record CreatedCards(int Count = 0, TopicRefusal Refusal = TopicRefusal.None);

public static class CardFields
{
    public const string Topic = "topicId";
    public const string Front = "front";
    public const string Back = "back";
    public const string Explanation = "explanation";

    public static IReadOnlyCollection<string> All { get; } = [Topic, Front, Back, Explanation];
}

public sealed record CardsWithoutTopic(int Count, IReadOnlyList<CardInfo> Cards);

public sealed record MovedCards(int Count = 0, TopicRefusal Refusal = TopicRefusal.None);

// Unavailable comes with Failed and was answered before anything was saved
public enum TopicRefusal
{
    None,
    TopicGone,
    TopicHidden,
    Unavailable,
}

// RemainingDue are cards that stay due, too many for today
public sealed record TodaysCards(IReadOnlyList<CardInfo> Cards, int RemainingDue, bool NewCardLimitReached = false);

public enum CardRating
{
    Again,
    Hard,
    Good,
    Easy,
}

// Number is the card's NextReviewNumber, ResponseTimeMs runs from showing the card to the rating
public sealed record CardReview(Guid CardId, int Number, CardRating Rating, int ResponseTimeMs, Guid? SessionId = null);

// Rating is the stored one, another tab may have been faster
public sealed record ReviewedCard(CardRating Rating, int NextReviewNumber);

public sealed record OwnCardsOfTopic(Guid TopicId, int OwnCards);

public sealed record TopicCardCount(Guid TopicId, int Cards, int Suspended, int Mistakes);

// NextCursor is null on the last page
public sealed record CardPage(IReadOnlyList<CardInfo> Cards, string? NextCursor = null);

// Source is null for a card the user wrote
public sealed record CardInfo(
    Guid Id,
    Guid TopicId,
    CardText Front,
    CardText Back,
    string Origin,
    bool Suspended = false,
    bool TextChanged = false,
    Guid? PairId = null,
    DateOnly? DueOn = null,
    int NextReviewNumber = 1,
    CardText? Explanation = null,
    CardSource? Source = null)
{
    public bool IsOwn => Origin == CardOrigins.Own;

    // The team only gets to see text the user didn't write
    public bool CanReport => !IsOwn && !TextChanged;
}

public sealed record CardSource(Guid DocumentId, Guid SectionId);

// As Flashcards names them, one the client doesn't know counts as made by the AI
public static class CardOrigins
{
    public const string Own = "own";
    public const string Generated = "generated";
    public const string Mistake = "mistake";
}

// Plain is what the user wrote, anything else is Markdown for SafeMarkdown
public sealed record CardText(string? Plain, IReadOnlyList<MarkdownText> Parts)
{
    // As Flashcards has it, only for editing
    public required string Raw { get; init; }

    public static CardText Own(string text) => new(text, []) { Raw = text };

    public static CardText Markdown(string text) => new(null, [text]) { Raw = text };

    // One right answer per line, Markdown would run them together
    public static CardText Answers(string text) =>
        new(null, [.. text.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(line => (MarkdownText)line)]) { Raw = text };
}

public sealed record SavedCard(bool AlreadySaved = false, CardRefusal Refusal = CardRefusal.None);

// The code of a 409 from Flashcards, Other is one the client doesn't know
public enum CardRefusal
{
    None,
    NotWrong,
    Flagged,
    TooLong,
    Removed,
    Other,
}