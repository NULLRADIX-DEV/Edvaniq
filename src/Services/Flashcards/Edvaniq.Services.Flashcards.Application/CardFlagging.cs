using Edvaniq.BuildingBlocks.Application;
using Edvaniq.Services.Flashcards.Contracts;

namespace Edvaniq.Services.Flashcards.Application;

// Pauses a card and its other direction, each sends ItemFlagged once, in the same save
public sealed class CardFlagging(IFlaggedCards cards, IEventOutbox outbox, TimeProvider time)
{
    private const int Tries = 5;

    // False for a card the user doesn't have
    public async Task<bool> FlagAsync(Guid cardId, CancellationToken cancellationToken)
    {
        for (var attempt = 1; attempt <= Tries; attempt++)
        {
            var found = await cards.FindBothDirectionsAsync(cardId, cancellationToken);
            if (found.Count == 0)
            {
                return false;
            }

            var now = time.GetUtcNow().UtcDateTime;
            var flagged = found.Where(card => card.Flag(now)).ToList();
            foreach (var card in flagged)
            {
                outbox.Add(new ItemFlagged(card.OwnerId, card.Id, card.TopicId, card.FlaggedAt!.Value));
            }

            // After a lost save look again, the other request may have changed only one of the two.
            if (flagged.Count == 0 || await cards.SaveAsync(cancellationToken))
            {
                return true;
            }
        }

        throw new InvalidOperationException($"The card kept changing, not flagged after {Tries} tries.");
    }
}