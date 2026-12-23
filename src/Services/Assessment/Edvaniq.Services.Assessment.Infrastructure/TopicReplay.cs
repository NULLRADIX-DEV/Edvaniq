using Edvaniq.BuildingBlocks.Application;
using Edvaniq.BuildingBlocks.Infrastructure;
using Edvaniq.BuildingBlocks.Infrastructure.Deletions;
using Edvaniq.Services.Assessment.Application;

using Microsoft.EntityFrameworkCore;

namespace Edvaniq.Services.Assessment.Infrastructure;

// Assessment keeps no note of its own, the list has them from the services that do.
internal sealed class TopicReplay(AssessmentDbContext db, IKnownTopics topics) : DeletionReplay(db)
{
    protected override IEnumerable<RememberedDeletion> Remembered() => [];

    protected override IEnumerable<RestoredRow> Find(IReadOnlyCollection<Guid> ids) =>
    [
        .. db.Questions.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .Where(question => question.TopicId != null && ids.Contains(question.TopicId.Value))
            .Select(question => new { question.OwnerId, Id = question.TopicId!.Value })
            .Distinct()
            .AsEnumerable()
            .Select(row => new RestoredRow(row.OwnerId, row.Id)),
        .. db.KnownTopics.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .Where(topic => ids.Contains(topic.TopicId))
            .Select(topic => new RestoredRow(topic.OwnerId, topic.TopicId)),
    ];

    protected override Task DeleteAsync(string ownerId, Guid id, DeletionEntry entry, CancellationToken cancellationToken) =>
        topics.DeleteAsync(ownerId, [id], cancellationToken);
}