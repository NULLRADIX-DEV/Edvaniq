using Edvaniq.BuildingBlocks.Infrastructure;
using Edvaniq.Services.Flashcards.Application;
using Edvaniq.Services.Flashcards.Domain;

using Microsoft.EntityFrameworkCore;

namespace Edvaniq.Services.Flashcards.Infrastructure;

// Across all users on purpose, the Api never registers it
internal sealed class Reports(FlashcardsDbContext db, TimeProvider time) : IReports
{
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

    public async Task<bool> HandleAsync(Guid cardId, CancellationToken cancellationToken)
    {
        var card = await Open(db)
            .Where(card => card.Id == cardId)
            .Select(card => new { card.PairId })
            .FirstOrDefaultAsync(cancellationToken);
        if (card is null)
        {
            return false;
        }

        var now = time.GetUtcNow().UtcDateTime;
        return await Open(db)
            .Where(other => other.Id == cardId || (card.PairId != null && other.PairId == card.PairId))
            .ExecuteUpdateAsync(
                update => update
                    .SetProperty(other => other.ReportHandledAt, now)
                    .SetProperty(other => other.Version, other => other.Version + 1),
                cancellationToken) > 0;
    }

    public static int CountOpen(FlashcardsDbContext db) => Open(db).Select(card => card.PairId ?? card.Id).Distinct().Count();

    private static IQueryable<Card> Open(FlashcardsDbContext db) =>
        db.Cards.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .Where(card => card.FlaggedAt != null && card.ReportHandledAt == null);
}