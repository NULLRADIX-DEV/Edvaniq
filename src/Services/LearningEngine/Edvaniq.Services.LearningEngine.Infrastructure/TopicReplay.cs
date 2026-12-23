using Edvaniq.BuildingBlocks.Application;
using Edvaniq.BuildingBlocks.Infrastructure;
using Edvaniq.BuildingBlocks.Infrastructure.Deletions;
using Edvaniq.Services.LearningEngine.Application;

using Microsoft.EntityFrameworkCore;

namespace Edvaniq.Services.LearningEngine.Infrastructure;

internal sealed class TopicReplay(LearningEngineDbContext db, IDeletedTopics topics) : DeletionReplay(db)
{
    protected override IEnumerable<RememberedDeletion> Remembered() =>
        db.DeletedTopics.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .Select(topic => new RememberedDeletion(topic.OwnerId, topic.TopicId, topic.DeletedAt, null))
            .ToList();

    protected override IEnumerable<RestoredRow> Find(IReadOnlyCollection<Guid> ids) =>
    [
        .. db.LearningRecords.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .Where(row => ids.Contains(row.TopicId))
            .Select(row => new { row.OwnerId, Id = row.TopicId })
            .Distinct()
            .AsEnumerable()
            .Select(row => new RestoredRow(row.OwnerId, row.Id)),
        .. db.MasteryCarries.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .Where(row => ids.Contains(row.TopicId))
            .Select(row => new { row.OwnerId, Id = row.TopicId })
            .Distinct()
            .AsEnumerable()
            .Select(row => new RestoredRow(row.OwnerId, row.Id)),
        .. db.TopicIntroductions.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .Where(row => ids.Contains(row.TopicId))
            .Select(row => new { row.OwnerId, Id = row.TopicId })
            .Distinct()
            .AsEnumerable()
            .Select(row => new RestoredRow(row.OwnerId, row.Id)),
        .. db.SelfAssessments.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .Where(row => ids.Contains(row.TopicId))
            .Select(row => new { row.OwnerId, Id = row.TopicId })
            .Distinct()
            .AsEnumerable()
            .Select(row => new RestoredRow(row.OwnerId, row.Id)),
        .. db.FlaggedItems.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .Where(row => ids.Contains(row.TopicId))
            .Select(row => new { row.OwnerId, Id = row.TopicId })
            .Distinct()
            .AsEnumerable()
            .Select(row => new RestoredRow(row.OwnerId, row.Id)),
        .. db.KnownTopics.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .Where(row => ids.Contains(row.TopicId))
            .Select(row => new { row.OwnerId, Id = row.TopicId })
            .Distinct()
            .AsEnumerable()
            .Select(row => new RestoredRow(row.OwnerId, row.Id)),
    ];

    protected override Task DeleteAsync(string ownerId, Guid id, DeletionEntry entry, CancellationToken cancellationToken) =>
        topics.RemoveAsync(ownerId, [id], cancellationToken);
}