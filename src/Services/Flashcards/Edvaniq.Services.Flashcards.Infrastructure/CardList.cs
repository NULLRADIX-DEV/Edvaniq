using Edvaniq.Services.Flashcards.Application;
using Edvaniq.Services.Flashcards.Domain;

using Microsoft.EntityFrameworkCore;

namespace Edvaniq.Services.Flashcards.Infrastructure;

internal sealed class CardList(FlashcardsDbContext db) : ICardList
{
    public async Task<IReadOnlyList<TopicCards>> CountAsync(CancellationToken cancellationToken) =>
        await db.Cards.Where(card => card.FlaggedAt == null)
            .GroupBy(card => card.TopicId)
            .OrderBy(cards => cards.Key)
            .Select(cards => new TopicCards(
                cards.Key, cards.Count(), cards.Count(card => card.Suspended), cards.Count(card => card.Origin == CardOrigin.Mistake)))
            .ToListAsync(cancellationToken);

    public async Task<CardPage> PageAsync(
        Guid topicId, CardOrigin? origin, CardPosition? after, int size, CancellationToken cancellationToken)
    {
        var query = db.Cards.AsNoTracking().Where(card => card.TopicId == topicId && card.FlaggedAt == null);
        if (origin is { } only)
        {
            query = query.Where(card => card.Origin == only);
        }

        if (after is { } last)
        {
            var (createdAt, id) = last;
            query = query.Where(card => card.CreatedAt > createdAt || (card.CreatedAt == createdAt && card.Id > id));
        }

        // One more than asked for tells whether there is a next page.
        var cards = await query.OrderBy(card => card.CreatedAt).ThenBy(card => card.Id).Take(size + 1).ToListAsync(cancellationToken);
        if (cards.Count <= size)
        {
            return new CardPage(cards, null);
        }

        cards.RemoveAt(size);
        return new CardPage(cards, new CardPosition(cards[^1].CreatedAt, cards[^1].Id));
    }
}