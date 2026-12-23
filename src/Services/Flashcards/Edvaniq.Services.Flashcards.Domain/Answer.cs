using Edvaniq.BuildingBlocks.Domain;

namespace Edvaniq.Services.Flashcards.Domain;

// One rating of a card, its id is the answerId of the learning record.
public sealed class Answer : IOwnedByUser
{
    // Only kept for a client that sends it again.
    public const int RetentionDays = 30;

    public const int MaxResponseTimeMs = 60 * 60 * 1000;

    private Answer()
    {
    }

    public Guid Id { get; private set; }

    public string OwnerId { get; private set; } = "";

    public Guid CardId { get; private set; }

    // The card's reviews count up from 1, each number is answered once.
    public int Number { get; private set; }

    // The card's topic at that time.
    public Guid TopicId { get; private set; }

    // Planning's session, unchecked. A wrong one only touches the user's own mastery.
    public Guid? SessionId { get; private set; }

    public CardRating Rating { get; private set; }

    public int ResponseTimeMs { get; private set; }

    // UTC, set by the server.
    public DateTime AnsweredAt { get; private set; }

    // What this review made of the card.
    public DateOnly DueOn { get; private set; }

    // The card had no history before, counts against the daily limit of new cards.
    public bool NewCard { get; private set; }

    // Only a forgotten card counts as wrong, FSRS sees it the same way.
    public bool Correct => Rating != CardRating.Again;

    // Rates the card too, so there's no answer without a new date.
    public static Answer Give(Card card, CardRating rating, int measuredMs, Guid? sessionId, DateTime utcNow, DateOnly? examDate = null)
    {
        var answeredAt = Microseconds.Of(utcNow);
        var newCard = card.DueOn is null;
        card.Review(rating, answeredAt, examDate);
        return new()
        {
            Id = Guid.NewGuid(),
            OwnerId = card.OwnerId,
            CardId = card.Id,
            Number = card.ReviewCount,
            TopicId = card.TopicId,
            SessionId = sessionId,
            Rating = rating,
            ResponseTimeMs = Math.Clamp(measuredMs, 0, MaxResponseTimeMs),
            AnsweredAt = answeredAt,
            DueOn = card.DueOn!.Value,
            NewCard = newCard,
        };
    }
}