using Edvaniq.BuildingBlocks.Application;
using Edvaniq.BuildingBlocks.Infrastructure;
using Edvaniq.BuildingBlocks.Infrastructure.Deletions;
using Edvaniq.Services.Flashcards.Application;

using Microsoft.EntityFrameworkCore;

namespace Edvaniq.Services.Flashcards.Infrastructure;

internal sealed class TopicReplay(FlashcardsDbContext db, IDeletedTopics topics) : DeletionReplay(db)
{
    protected override bool NeedsChoice => true;

    protected override IEnumerable<RememberedDeletion> Remembered() =>
        db.DeletedTopics.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .Select(topic => new RememberedDeletion(topic.OwnerId, topic.TopicId, topic.DeletedAt, topic.DeleteOwnCards))
            .ToList();

    protected override IEnumerable<RestoredRow> Find(IReadOnlyCollection<Guid> ids) =>
    [
        .. db.Cards.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .Where(card => ids.Contains(card.TopicId))
            .Select(card => new { card.OwnerId, Id = card.TopicId })
            .Distinct()
            .AsEnumerable()
            .Select(row => new RestoredRow(row.OwnerId, row.Id)),
        .. db.KnownTopics.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .Where(topic => ids.Contains(topic.TopicId))
            .Select(topic => new RestoredRow(topic.OwnerId, topic.TopicId)),
    ];

    protected override Task DeleteAsync(string ownerId, Guid id, DeletionEntry entry, CancellationToken cancellationToken) =>
        topics.DeleteAsync(ownerId, id, entry.Choice ?? false, entry.DeletedAt, cancellationToken);
}