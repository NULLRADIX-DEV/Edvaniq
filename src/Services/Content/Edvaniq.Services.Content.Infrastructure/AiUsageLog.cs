using Edvaniq.BuildingBlocks.AI;
using Edvaniq.Services.Content.Domain;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Edvaniq.Services.Content.Infrastructure;

// Stores every attempt of an AI call right after it, in a save of its own: the money is spent even when the save of
// the document fails later, say on a second worker. A database that is away for a moment costs the rows of this call,
// not the analysis.
public sealed class AiUsageLog(IServiceScopeFactory scopes, ILogger<AiUsageLog> logger)
{
    public async Task RecordAsync(
        Document document, string purpose, string promptVersion, AiReference reference, IReadOnlyList<AiTry> tries,
        string fallbackModel, CancellationToken cancellationToken)
    {
        // The demo asks no provider and costs nothing, so the cost log has nothing to say about it (#411, A93).
        if (tries.Count == 0 || document.Origin == DocumentOrigin.Demo)
        {
            return;
        }

        var callId = Guid.NewGuid();
        var attempts = AttemptsOf(callId, document.OwnerId, document.Id, purpose, promptVersion, reference, tries, fallbackModel);
        if (IsSimulated(attempts))
        {
            ContentLog.AiUsageSimulated(
                logger, purpose, document.Id, reference.TopicId, reference.SummaryId, callId, attempts.Count,
                attempts.Sum(attempt => attempt.InputTokens), attempts.Sum(attempt => attempt.OutputTokens),
                attempts.Sum(attempt => attempt.DurationMs), promptVersion, attempts[^1].Model);
        }
        else
        {
            ContentLog.AiUsage(
                logger, purpose, document.Id, reference.TopicId, reference.SummaryId, callId, attempts.Count,
                attempts.Sum(attempt => attempt.InputTokens), attempts.Sum(attempt => attempt.OutputTokens),
                attempts.Sum(attempt => attempt.Cost ?? 0), attempts.Count(attempt => attempt.Cost is null),
                attempts.Sum(attempt => attempt.DurationMs), promptVersion, attempts[^1].Model);
        }

        if (await StoreAsync(attempts, cancellationToken) is { } exception)
        {
            ContentLog.AiUsageNotStored(logger, exception, purpose, document.Id);
        }
    }

    // A call of an outline, without a document.
    public async Task RecordOutlineAsync(
        TopicOutline outline, string purpose, string promptVersion, IReadOnlyList<AiTry> tries, string fallbackModel,
        CancellationToken cancellationToken)
    {
        if (tries.Count == 0)
        {
            return;
        }

        var callId = Guid.NewGuid();
        var attempts = AttemptsOf(
            callId, outline.OwnerId, Guid.Empty, purpose, promptVersion, AiReference.Outline(outline.Id), tries, fallbackModel);
        if (IsSimulated(attempts))
        {
            ContentLog.AiUsageOfOutlineSimulated(
                logger, purpose, outline.Id, callId, attempts.Count, attempts.Sum(attempt => attempt.InputTokens),
                attempts.Sum(attempt => attempt.OutputTokens), attempts.Sum(attempt => attempt.DurationMs), promptVersion, attempts[^1].Model);
        }
        else
        {
            ContentLog.AiUsageOfOutline(
                logger, purpose, outline.Id, callId, attempts.Count, attempts.Sum(attempt => attempt.InputTokens),
                attempts.Sum(attempt => attempt.OutputTokens), attempts.Sum(attempt => attempt.Cost ?? 0),
                attempts.Count(attempt => attempt.Cost is null), attempts.Sum(attempt => attempt.DurationMs), promptVersion, attempts[^1].Model);
        }

        if (await StoreAsync(attempts, cancellationToken) is { } exception)
        {
            ContentLog.AiUsageOfOutlineNotStored(logger, exception, purpose, outline.Id);
        }
    }

    private static bool IsSimulated(List<AiAttempt> attempts) => attempts.All(attempt => attempt.Model == SimulatedChatClient.Provider);

    private static List<AiAttempt> AttemptsOf(
        Guid callId, string ownerId, Guid documentId, string purpose, string promptVersion, AiReference reference,
        IReadOnlyList<AiTry> tries, string fallbackModel) =>
        [.. tries.Select(attempt => AiAttempt.Of(
            callId, attempt.Number, ownerId, documentId, purpose, attempt.ModelId ?? fallbackModel, promptVersion, attempt.StartedAt,
            attempt.Duration, attempt.InputTokens, attempt.OutputTokens, attempt.Cost, OutcomeOf(attempt.Outcome), reference))];

    // The failure, null once the rows are stored.
    private async Task<Exception?> StoreAsync(List<AiAttempt> attempts, CancellationToken cancellationToken)
    {
        try
        {
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ContentDbContext>();
            db.AiAttempts.AddRange(attempts);
            await db.SaveChangesAsync(cancellationToken);
            return null;
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            return exception;
        }
    }

    // A call answered from a stored answer (AiAnswers): no attempt, so no row, only the line in the log.
    public void Reused(Document document, string purpose, string promptVersion, AiReference reference, string model) =>
        ContentLog.AiUsageReused(logger, purpose, document.Id, reference.TopicId, reference.SummaryId, promptVersion, model);

    private static AiAttemptOutcome OutcomeOf(AiTryOutcome outcome) => outcome switch
    {
        AiTryOutcome.Answered => AiAttemptOutcome.Answered,
        AiTryOutcome.Unusable => AiAttemptOutcome.Unusable,
        _ => AiAttemptOutcome.Failed,
    };
}