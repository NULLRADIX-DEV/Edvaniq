using Edvaniq.BuildingBlocks.Infrastructure;
using Edvaniq.Services.Flashcards.Application;
using Edvaniq.Services.Flashcards.Domain;

using Microsoft.EntityFrameworkCore;

namespace Edvaniq.Services.Flashcards.Infrastructure;

internal sealed class CardFronts(FlashcardsDbContext db) : ICardFronts
{
    // Card.WrittenByUser as a query. Flagged cards count too, nobody wants those again.
    public async Task<IReadOnlyList<string>> OfTopicAsync(Guid topicId, CancellationToken cancellationToken) =>
        await db.Cards.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .Where(card => card.TopicId == topicId && card.Origin != CardOrigin.Own && !card.TextChanged)
            .OrderByDescending(card => card.CreatedAt).ThenBy(card => card.Id)
            .Select(card => card.Front)
            .Take(ICardFronts.MaxFronts)
            .ToListAsync(cancellationToken);
}