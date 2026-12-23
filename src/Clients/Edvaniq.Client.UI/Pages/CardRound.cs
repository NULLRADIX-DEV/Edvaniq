using Edvaniq.Client.Core;

namespace Edvaniq.Client.UI.Pages;

// The cards of one round. A card rated "again" comes back once the others are through.
public sealed class CardRound(IEnumerable<CardInfo> cards)
{
    private readonly List<CardInfo> open = [.. cards];
    private readonly HashSet<Guid> learned = [];

    public CardInfo? Current => open.Count > 0 ? open[0] : null;

    public int Left => open.Count;

    // Cards, not ratings
    public int Learned => learned.Count;

    // Without an answer from the server the rating counted long ago
    public void Rate(ReviewedCard? reviewed)
    {
        var card = open[0];
        open.RemoveAt(0);
        learned.Add(card.Id);
        if (reviewed is { Rating: CardRating.Again })
        {
            open.Add(card with { NextReviewNumber = reviewed.NextReviewNumber });
        }
    }

    // A report takes the other direction along
    public void Remove(CardInfo card, bool withPair) =>
        open.RemoveAll(other => other.Id == card.Id || (withPair && card.PairId is not null && other.PairId == card.PairId));
}