namespace Edvaniq.Client.Core;

// Flashcards the user keeps, stored in Flashcards
public interface ICards
{
    // Rejected comes with the reason in Value.Refusal, NotFound is an answer or question that's gone
    Task<CallOutcome<SavedCard>> SaveAnswerAsync(Guid answerId, CancellationToken cancellationToken = default);

    // Only topics with cards, also ones Knowledge no longer has
    Task<CallOutcome<IReadOnlyList<TopicCardCount>>> CountAsync(CancellationToken cancellationToken = default);

    // Oldest first and without subtopics, cursor is NextCursor of the page before
    Task<CallOutcome<CardPage>> PageAsync(Guid topicId, string? origin = null, string? cursor = null, CancellationToken cancellationToken = default);

    // A card studied both ways goes with its other direction
    Task<CallOutcome<bool>> FlagAsync(Guid cardId, ReportReason? reason, CancellationToken cancellationToken = default);

    // The user's own cards whose topic is gone, only the oldest come along
    Task<CallOutcome<CardsWithoutTopic>> WithoutTopicAsync(CancellationToken cancellationToken = default);

    // Every card without a topic, also those that didn't come along
    Task<CallOutcome<MovedCards>> AssignAllAsync(Guid topicId, CancellationToken cancellationToken = default);

    // Only for a card the user wrote, Rejected comes with the reason in Value.Refusal
    Task<CallOutcome<MovedCards>> MoveAsync(CardInfo card, Guid topicId, CancellationToken cancellationToken = default);
}

public sealed record CardsWithoutTopic(int Count, IReadOnlyList<CardInfo> Cards);

public sealed record MovedCards(int Count = 0, MoveRefusal Refusal = MoveRefusal.None);

// Unavailable comes with Failed and was answered before anything was saved
public enum MoveRefusal
{
    None,
    TopicGone,
    TopicHidden,
    Unavailable,
}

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
    public static CardText Own(string text) => new(text, []);

    public static CardText Markdown(string text) => new(null, [text]);

    // One right answer per line, Markdown would run them together
    public static CardText Answers(string text) =>
        new(null, [.. text.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(line => (MarkdownText)line)]);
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