using Edvaniq.BuildingBlocks.Application;
using Edvaniq.BuildingBlocks.Infrastructure;
using Edvaniq.BuildingBlocks.Messaging;
using Edvaniq.Services.Content.Application;
using Edvaniq.Services.Content.Contracts;

using Microsoft.EntityFrameworkCore;

namespace Edvaniq.Services.Content.Infrastructure;

// One event and one save per document and topic, a broken run just goes on with the rest next time.
internal sealed class CardResend(ContentDbContext db, IEventOutbox outbox, TimeProvider time) : ICardResend
{
    public async Task<ResendResult> ResendAsync(CancellationToken cancellationToken)
    {
        var unsent = db.Cards.IgnoreQueryFilters([ServiceDbContext.OwnerFilter]).Where(card => card.SentAt == null);
        var groups = await unsent.GroupBy(card => new { card.OwnerId, card.DocumentId, card.TopicId })
            .Select(group => new { group.Key.OwnerId, group.Key.DocumentId, group.Key.TopicId, Count = group.Count() })
            .ToListAsync(cancellationToken);
        var (sent, leftOut) = (0, 0);
        foreach (var group in groups)
        {
            db.ChangeTracker.Clear();
            var hash = DeletedUser.HashOf(group.OwnerId);
            var cards = await db.Set<DeletedUser>().AnyAsync(user => user.Hash == hash, cancellationToken)
                ? []
                : await unsent
                    .Where(card => card.OwnerId == group.OwnerId && card.DocumentId == group.DocumentId && card.TopicId == group.TopicId)
                    .OrderBy(card => card.Id)
                    .ToListAsync(cancellationToken);
            if (cards.Count > 0)
            {
                var now = time.GetUtcNow().UtcDateTime;
                cards.ForEach(card => card.MarkSent(now));

                // Nobody reads the position of an event with a topic id.
                outbox.Add(new ItemsGenerated(group.OwnerId, group.DocumentId, 0, [.. cards.Select(ItemOf)], group.TopicId));
                try
                {
                    await db.SaveChangesAsync(cancellationToken);
                }
                catch (DbUpdateConcurrencyException)
                {
                    cards = [];
                }
            }

            sent += cards.Count;
            leftOut += Math.Max(group.Count - cards.Count, 0);
        }

        return new(sent, leftOut);
    }

    private static GeneratedItem ItemOf(Domain.Card card) => new(
        card.Id, ItemKind.Card, card.DocumentId, card.SectionId, card.ModelId, card.PromptVersion, null, new GeneratedCard(card.Front, card.Back));
}