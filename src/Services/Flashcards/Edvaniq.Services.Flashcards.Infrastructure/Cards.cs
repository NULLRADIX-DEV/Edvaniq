using Edvaniq.Services.Flashcards.Application;
using Edvaniq.Services.Flashcards.Domain;

using Microsoft.EntityFrameworkCore;

namespace Edvaniq.Services.Flashcards.Infrastructure;

internal sealed class Cards(FlashcardsDbContext db) : ICards
{
    public Task<Card?> FindAsync(Guid id, CancellationToken cancellationToken) =>
        db.Cards.AsNoTracking().FirstOrDefaultAsync(card => card.Id == id, cancellationToken);
}