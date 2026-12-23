using Edvaniq.BuildingBlocks.Domain;

namespace Edvaniq.Services.Assessment.Domain;

// What the team decided on a report, without any content. Keeps a deleted question from coming back
public sealed class ReportDecision : IOwnedByUser
{
    // Longer than the broker can still deliver the item once more
    public const int RetentionDays = 30;

    private ReportDecision(string ownerId, Guid itemId, ReportVerdict verdict, ReportReason? reason, DateTime flaggedAt, DateTime decidedAt)
    {
        OwnerId = ownerId;
        ItemId = itemId;
        Verdict = verdict;
        Reason = reason;
        FlaggedAt = flaggedAt;
        DecidedAt = decidedAt;
    }

    public Guid Id { get; private set; } = Guid.NewGuid();

    public string OwnerId { get; private set; }

    public Guid ItemId { get; private set; }

    public ReportVerdict Verdict { get; private set; }

    public ReportReason? Reason { get; private set; }

    public DateTime FlaggedAt { get; private set; }

    public DateTime DecidedAt { get; private set; }

    public static ReportDecision Of(Question question, ReportVerdict verdict, DateTime now)
    {
        var flaggedAt = question.FlaggedAt ?? throw new ArgumentException("The question is not flagged.", nameof(question));
        return new(question.OwnerId, question.Id, verdict, question.ReportReason, flaggedAt, ReportTime.After(now, flaggedAt));
    }
}

public enum ReportVerdict
{
    Released,
    Deleted,
}