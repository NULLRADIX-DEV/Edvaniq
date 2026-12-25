using Edvaniq.BuildingBlocks.Domain;

namespace Edvaniq.Services.Flashcards.Domain;

// What the team decided on a report, without any content. Keeps a deleted card from coming back.
public sealed class ReportDecision : IOwnedByUser
{
    // Longer than the broker can still deliver the card once more
    public const int RetentionDays = 30;

    private ReportDecision(
        string ownerId, Guid itemId, Guid? questionId, Guid? documentId, ReportVerdict verdict, ReportReason? reason, DateTime? flaggedAt, DateTime? decidedAt)
    {
        OwnerId = ownerId;
        ItemId = itemId;
        QuestionId = questionId;
        DocumentId = documentId;
        Verdict = verdict;
        Reason = reason;
        FlaggedAt = flaggedAt;
        DecidedAt = decidedAt;
    }

    public Guid Id { get; private set; } = Guid.NewGuid();

    public string OwnerId { get; private set; }

    public Guid ItemId { get; private set; }

    // Saving the same question again would make a new card with a new id.
    public Guid? QuestionId { get; private set; }

    // The decision goes with it, a question without its document can't be saved
    public Guid? DocumentId { get; private set; }

    public ReportVerdict Verdict { get; private set; }

    public ReportReason? Reason { get; private set; }

    // Both times and the reason are null once the retention is over
    public DateTime? FlaggedAt { get; private set; }

    public DateTime? DecidedAt { get; private set; }

    public static ReportDecision Of(Card card, ReportVerdict verdict, DateTime now)
    {
        ArgumentNullException.ThrowIfNull(card);

        var flaggedAt = card.FlaggedAt ?? throw new ArgumentException("The card is not flagged.", nameof(card));
        return new(card.OwnerId, card.Id, card.QuestionId, card.DocumentId, verdict, card.ReportReason, flaggedAt, ReportTime.After(now, flaggedAt));
    }
}

public enum ReportVerdict
{
    Released,
    Deleted,
}