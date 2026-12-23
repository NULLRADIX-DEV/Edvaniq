using Edvaniq.BuildingBlocks.Application;
using Edvaniq.Services.Flashcards.Contracts;
using Edvaniq.Services.Flashcards.Domain;

using Microsoft.Extensions.Logging;

namespace Edvaniq.Services.Flashcards.Application;

// Pauses a card and its other direction, each sends ItemFlagged once, in the same save
public sealed partial class CardFlagging(
    IFlaggedCards cards, IEventOutbox outbox, TimeProvider time, ILogger<CardFlagging> logger)
{
    private const int Tries = 5;

    // False for a card the user doesn't have
    public async Task<bool> FlagAsync(Guid cardId, ReportReason? reason, CancellationToken cancellationToken)
    {
        for (var attempt = 1; attempt <= Tries; attempt++)
        {
            var found = await cards.FindBothDirectionsAsync(cardId, cancellationToken);
            if (found.Count == 0)
            {
                return false;
            }

            var released = await cards.LastReleasesAsync([.. found.Select(card => card.Id)], cancellationToken);
            var now = time.GetUtcNow().UtcDateTime;
            var flagged = found
                .Where(card => card.Flag(now, reason, released.TryGetValue(card.Id, out var releasedAt) ? releasedAt : null))
                .ToList();
            foreach (var card in flagged)
            {
                outbox.Add(new ItemFlagged(card.OwnerId, card.Id, card.TopicId, card.FlaggedAt!.Value));
            }

            if (flagged.Count == 0)
            {
                return true;
            }

            // After a lost save look again, the other request may have changed only one of the two.
            if (await cards.SaveAsync(cancellationToken))
            {
                LogReceived();
                return true;
            }
        }

        throw new InvalidOperationException($"The card kept changing, not flagged after {Tries} tries.");
    }

    // Tells the team to look, so it names neither the card nor the user.
    [LoggerMessage(EventId = 34200, EventName = "ReportReceived", Level = LogLevel.Information, Message = "A card was reported")]
    private partial void LogReceived();
}