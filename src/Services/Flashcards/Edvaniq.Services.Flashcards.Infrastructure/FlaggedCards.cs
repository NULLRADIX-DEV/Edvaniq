using Edvaniq.Services.Flashcards.Application;
using Edvaniq.Services.Flashcards.Domain;

using Microsoft.EntityFrameworkCore;

using MySql.Data.MySqlClient;

namespace Edvaniq.Services.Flashcards.Infrastructure;

// No query here mentions the owner: the filter of ServiceDbContext adds it to every one of them.
internal sealed class FlaggedCards(FlashcardsDbContext db) : IFlaggedCards
{
    private const int Deadlock = 1213;

    public async Task<IReadOnlyList<Card>> FindBothDirectionsAsync(Guid id, CancellationToken cancellationToken) =>
        await db.Cards
            .Where(card => card.Id == id || db.Cards.Any(other => other.Id == id && other.PairId == card.PairId && other.PairId != null))
            .ToListAsync(cancellationToken);

    // Loses against another flag or a review, the outbox rows roll back with it.
    public async Task<bool> SaveAsync(CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateException exception) when (IsConflict(exception))
        {
            db.ChangeTracker.Clear();
            return false;
        }
    }

    private static bool IsConflict(DbUpdateException exception) =>
        exception is DbUpdateConcurrencyException || exception.InnerException is MySqlException { Number: Deadlock };
}