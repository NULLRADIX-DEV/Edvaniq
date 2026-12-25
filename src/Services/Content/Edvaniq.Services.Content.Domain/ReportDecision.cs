using Edvaniq.BuildingBlocks.Domain;

namespace Edvaniq.Services.Content.Domain;

// What the team decided on a reported summary, without any content
public sealed class ReportDecision : IOwnedByUser
{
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

    public static ReportDecision Of(
        string ownerId, Guid summaryId, ReportVerdict verdict, ReportReason? reason, DateTime flaggedAt, DateTime decidedAt) =>
        new(ownerId, summaryId, verdict, reason, flaggedAt, decidedAt);
}

public enum ReportVerdict
{
    Released,
    Deleted,
}