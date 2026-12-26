namespace Edvaniq.Client.Core;

// New cards for a topic, written by the AI on request
public interface ICardRequests
{
    // A round already under way comes back as it is. NotReady means there is no material yet.
    Task<CallOutcome<CardBatch>> RequestAsync(Guid topicId, CancellationToken cancellationToken = default);

    // NotFound when nobody ever asked
    Task<CallOutcome<CardBatch>> GetAsync(Guid topicId, CancellationToken cancellationToken = default);
}

public enum CardBatchStatus
{
    Pending,
    Ready,
    Failed,
}

// Ready with 0 new cards means the material gave nothing new
public sealed record CardBatch(CardBatchStatus Status, int NewCards, string? FailureReason, DateTime RequestedAt);