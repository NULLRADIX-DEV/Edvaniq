using System.Globalization;

using Edvaniq.BuildingBlocks.Application;
using Edvaniq.BuildingBlocks.Infrastructure;
using Edvaniq.BuildingBlocks.Infrastructure.Deletions;
using Edvaniq.Services.Planning.Application;
using Edvaniq.Services.Planning.Domain;

using Microsoft.EntityFrameworkCore;

namespace Edvaniq.Services.Planning.Infrastructure;

internal sealed class LearningGoalReplay(PlanningDbContext db, ILearningGoalDeletion deletion) : DeletionReplay(db)
{
    protected override IEnumerable<RememberedDeletion> Remembered() =>
        db.DeletedLearningGoals.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .Select(goal => new RememberedDeletion(goal.OwnerId, goal.LearningGoalId, goal.DeletedAt, goal.DeleteOwnCards))
            .ToList();

    // Sessions and done blocks can't outlive their goal.
    protected override IEnumerable<RestoredRow> Find(IReadOnlyCollection<Guid> ids) =>
    [
        .. db.LearningGoals.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .Where(goal => ids.Contains(goal.Id))
            .Select(goal => new RestoredRow(goal.OwnerId, goal.Id)),
        .. db.TopicsSnapshots.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .Where(snapshot => ids.Contains(snapshot.LearningGoalId))
            .Select(snapshot => new RestoredRow(snapshot.OwnerId, snapshot.LearningGoalId)),
        .. db.KnownTopics.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .Where(topic => ids.Contains(topic.LearningGoalId))
            .Select(topic => new { topic.OwnerId, topic.LearningGoalId })
            .Distinct()
            .AsEnumerable()
            .Select(topic => new RestoredRow(topic.OwnerId, topic.LearningGoalId)),
    ];

    protected override Task DeleteAsync(string ownerId, Guid id, DeletionEntry entry, CancellationToken cancellationToken) =>
        deletion.RepeatAsync(ownerId, id, entry.DeletedAt, entry.Choice ?? false, cancellationToken);

    // Kept until the user turns up, their next default goal would get the id again.
    protected override async Task NothingFoundAsync(IReadOnlyList<DeletionEntry> entries, CancellationToken cancellationToken)
    {
        var known = await db.OwnerlessGoalDeletions.Select(goal => goal.LearningGoalId).ToHashSetAsync(cancellationToken);
        db.OwnerlessGoalDeletions.AddRange(entries
            .Select(entry => OwnerlessGoalDeletion.Of(Guid.Parse(entry.Key, CultureInfo.InvariantCulture), entry.DeletedAt, entry.Choice ?? false))
            .Where(goal => !known.Contains(goal.LearningGoalId)));
    }
}