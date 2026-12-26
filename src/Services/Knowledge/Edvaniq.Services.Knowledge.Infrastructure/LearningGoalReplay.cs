using Edvaniq.BuildingBlocks.Application;
using Edvaniq.BuildingBlocks.Infrastructure;
using Edvaniq.BuildingBlocks.Infrastructure.Deletions;
using Edvaniq.Services.Knowledge.Application;

using Microsoft.EntityFrameworkCore;

namespace Edvaniq.Services.Knowledge.Infrastructure;

internal sealed class LearningGoalReplay(KnowledgeDbContext db, IDeletedLearningGoals goals) : DeletionReplay(db)
{
    protected override IEnumerable<RememberedDeletion> Remembered() =>
        db.DeletedLearningGoals.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .Select(goal => new RememberedDeletion(goal.OwnerId, goal.LearningGoalId, goal.DeletedAt, goal.DeleteOwnCards))
            .ToList();

    protected override IEnumerable<RestoredRow> Find(IReadOnlyCollection<Guid> ids) =>
        db.Topics.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .Where(topic => ids.Contains(topic.LearningGoalId))
            .Select(topic => new RestoredRow(topic.OwnerId, topic.LearningGoalId))
            .ToList();

    protected override Task DeleteAsync(string ownerId, Guid id, DeletionEntry entry, CancellationToken cancellationToken) =>
        goals.DeleteAsync(ownerId, id, entry.Choice ?? false, cancellationToken);
}