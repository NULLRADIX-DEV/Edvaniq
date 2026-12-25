using Edvaniq.BuildingBlocks.Application;
using Edvaniq.BuildingBlocks.Infrastructure;
using Edvaniq.Services.Flashcards.Application;
using Edvaniq.Services.Flashcards.Contracts;
using Edvaniq.Services.Flashcards.Domain;

using Microsoft.EntityFrameworkCore;

namespace Edvaniq.Services.Flashcards.Infrastructure;

// Across all users on purpose, the Api never registers it
internal sealed class Reports(FlashcardsDbContext db, IEventOutbox outbox, TimeProvider time) : IReports
{
    private const int MaxTries = 5;

    // Text the user wrote never leaves the database.
    public async Task<IReadOnlyList<Report>> ListOpenAsync(CancellationToken cancellationToken)
    {
        var cards = await Open(db)
            .Select(card => new
            {
                card.Id,
                card.PairId,
                card.FlaggedAt,
                card.ReportReason,
                Front = card.Origin != CardOrigin.Own && !card.TextChanged ? card.Front : null,
                Back = card.Origin != CardOrigin.Own && !card.TextChanged ? card.Back : null,
                Explanation = card.Origin != CardOrigin.Own && !card.TextChanged ? card.Explanation : null,
                card.ModelId,
                card.PromptVersion,
            })
            .ToListAsync(cancellationToken);
        return [.. cards
            .GroupBy(card => card.PairId ?? card.Id)
            .Select(pair => pair.MinBy(card => card.Id)!)
            .Select(card => new Report(
                card.Id,
                card.FlaggedAt!.Value,
                card.ReportReason,
                card.Front is null ? null : new GeneratedText(card.Front, card.Back!, card.Explanation, card.ModelId!, card.PromptVersion!)))
            .OrderBy(report => report.FlaggedAt)
            .ThenBy(report => report.CardId)];
    }

    public async Task<ReleaseResult> ReleaseAsync(Guid cardId, CancellationToken cancellationToken)
    {
        var released = await DecideAsync(cardId, ReportVerdict.Released, (card, decision) =>
        {
            Send(card, decision);
            card.Release();
        }, cancellationToken);
        return released ? ReleaseResult.Released
            : await SendAgainAsync(cardId, cancellationToken) ? ReleaseResult.SentAgain
            : ReleaseResult.NoOpenReport;
    }

    public async Task<DeleteResult> DeleteAsync(Guid cardId, CancellationToken cancellationToken)
    {
        var written = false;
        var deleted = await DecideAsync(cardId, ReportVerdict.Deleted, (card, _) => db.Cards.Remove(card), cancellationToken,
            cards => !(written = cards.Any(card => card.WrittenByUser)));
        return deleted ? DeleteResult.Deleted : written ? DeleteResult.WrittenByUser : DeleteResult.NoOpenReport;
    }

    public static int CountOpen(FlashcardsDbContext db) => Open(db).Select(card => card.PairId ?? card.Id).Distinct().Count();

    private static IQueryable<Card> Open(FlashcardsDbContext db) =>
        db.Cards.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .Where(card => card.FlaggedAt != null && card.ReportHandledAt == null);

    private static IQueryable<Card> BothDirections(IQueryable<Card> cards, Guid cardId) =>
        cards.Where(card => card.Id == cardId || (card.PairId != null && cards.Any(other => other.Id == cardId && other.PairId == card.PairId)));

    private async Task<bool> DecideAsync(
        Guid cardId, ReportVerdict verdict, Action<Card, ReportDecision> apply, CancellationToken cancellationToken,
        Func<IReadOnlyList<Card>, bool>? allowed = null)
    {
        for (var tries = 1; ; tries++)
        {
            var cards = await BothDirections(Open(db), cardId).ToListAsync(cancellationToken);
            if (cards.Count == 0 || allowed?.Invoke(cards) == false)
            {
                return false;
            }

            var now = time.GetUtcNow().UtcDateTime;
            foreach (var card in cards)
            {
                var decision = ReportDecision.Of(card, verdict, now);
                db.ReportDecisions.Add(decision);
                apply(card, decision);
            }

            try
            {
                await db.SaveChangesAsync(cancellationToken);
                return true;
            }
            catch (DbUpdateException exception) when (tries < MaxTries && FlaggedCards.IsConflict(exception))
            {
                // The user changed or deleted the card at the same time
                db.ChangeTracker.Clear();
            }
        }
    }

    // An older LearningEngine drops a release, hence the second chance
    private async Task<bool> SendAgainAsync(Guid cardId, CancellationToken cancellationToken)
    {
        db.ChangeTracker.Clear();
        var released = db.Cards.IgnoreQueryFilters([ServiceDbContext.OwnerFilter]).AsNoTracking().Where(card => card.FlaggedAt == null);
        var cards = await BothDirections(released, cardId).ToListAsync(cancellationToken);
        var ids = cards.Select(card => card.Id).ToList();
        var decisions = await db.ReportDecisions.IgnoreQueryFilters([ServiceDbContext.OwnerFilter]).AsNoTracking()
            .Where(decision => ids.Contains(decision.ItemId) && decision.Verdict == ReportVerdict.Released)
            .ToListAsync(cancellationToken);
        foreach (var card in cards)
        {
            if (decisions.Where(decision => decision.ItemId == card.Id).MaxBy(decision => decision.DecidedAt) is { } last)
            {
                Send(card, last);
            }
        }

        await db.SaveChangesAsync(cancellationToken);
        return decisions.Count > 0;
    }

    private void Send(Card card, ReportDecision release) =>
        outbox.Add(new ItemFlagged(card.OwnerId, card.Id, card.TopicId, release.FlaggedAt!.Value, release.DecidedAt));
}