using Edvaniq.BuildingBlocks.Infrastructure;
using Edvaniq.Services.Flashcards.Application;
using Edvaniq.Services.Flashcards.Domain;

using Microsoft.EntityFrameworkCore;

namespace Edvaniq.Services.Flashcards.Infrastructure;

internal sealed class DeletedTopics(FlashcardsDbContext db) : IDeletedTopics
{
    // Locks the row or its gap, like GeneratedCards does for a document.
    public async Task<bool> IsDeletedAsync(string ownerId, Guid topicId, CancellationToken cancellationToken) =>
        (await db.DeletedTopics
            .FromSql($"SELECT * FROM DeletedTopics WHERE OwnerId = {ownerId} AND TopicId = {topicId} FOR SHARE")
            .IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .AsNoTracking()
            .ToListAsync(cancellationToken)).Count > 0;

    public async Task<IReadOnlySet<Guid>> AmongAsync(string ownerId, IReadOnlyCollection<Guid> topicIds, CancellationToken cancellationToken) =>
        (await db.DeletedTopics.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .Where(topic => topic.OwnerId == ownerId && topicIds.Contains(topic.TopicId))
            .Select(topic => topic.TopicId)
            .ToListAsync(cancellationToken))
        .ToHashSet();

    // The first deletion decides about the user's own cards. The answers go with their cards.
    public async Task DeleteAsync(string ownerId, Guid topicId, bool ownCards, DateTime deletedAt, CancellationToken cancellationToken)
    {
        if (await IsDeletedAsync(ownerId, topicId, cancellationToken))
        {
            return;
        }

        db.DeletedTopics.Add(DeletedTopic.Of(ownerId, topicId, deletedAt, ownCards));
        db.KnownTopics.RemoveRange(await db.KnownTopics.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .Where(topic => topic.OwnerId == ownerId && topic.TopicId == topicId)
            .ToListAsync(cancellationToken));
        var cards = await db.Cards
            .FromSql($"SELECT SQL_BUFFER_RESULT * FROM Cards WHERE OwnerId = {ownerId} AND TopicId = {topicId} FOR UPDATE")
            .IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .ToListAsync(cancellationToken);
        db.Cards.RemoveRange(cards.Where(card => ownCards || card.Origin != CardOrigin.Own));
    }
}