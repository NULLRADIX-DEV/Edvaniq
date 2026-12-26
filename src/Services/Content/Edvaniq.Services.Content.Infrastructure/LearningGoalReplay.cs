using Edvaniq.BuildingBlocks.Application;
using Edvaniq.BuildingBlocks.Infrastructure;
using Edvaniq.BuildingBlocks.Infrastructure.Deletions;
using Edvaniq.Services.Content.Application;

using Microsoft.EntityFrameworkCore;

namespace Edvaniq.Services.Content.Infrastructure;

internal sealed class LearningGoalReplay(ContentDbContext db, IDeletedLearningGoals goals) : DeletionReplay(db)
{
    protected override IEnumerable<RememberedDeletion> Remembered() =>
        db.DeletedLearningGoals.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .Select(goal => new RememberedDeletion(goal.OwnerId, goal.LearningGoalId, goal.DeletedAt, goal.DeleteOwnCards))
            .ToList();

    protected override IEnumerable<RestoredRow> Find(IReadOnlyCollection<Guid> ids) =>
    [
        .. db.Documents.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .Where(document => document.LearningGoalId != null && ids.Contains(document.LearningGoalId.Value))
            .Select(document => new RestoredRow(document.OwnerId, document.LearningGoalId!.Value)),
        .. db.TopicSummaries.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .Where(summary => summary.LearningGoalId != null && ids.Contains(summary.LearningGoalId.Value))
            .Select(summary => new RestoredRow(summary.OwnerId, summary.LearningGoalId!.Value)),
        .. db.CardRequests.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .Where(request => request.LearningGoalId != null && ids.Contains(request.LearningGoalId.Value))
            .Select(request => new RestoredRow(request.OwnerId, request.LearningGoalId!.Value)),
        .. db.TopicOutlines.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .Where(outline => ids.Contains(outline.LearningGoalId))
            .Select(outline => new RestoredRow(outline.OwnerId, outline.LearningGoalId)),
        .. db.DemoGoals.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .Where(demo => ids.Contains(demo.LearningGoalId))
            .Select(demo => new RestoredRow(demo.OwnerId, demo.LearningGoalId)),
    ];

    protected override Task DeleteAsync(string ownerId, Guid id, DeletionEntry entry, CancellationToken cancellationToken) =>
        goals.DeleteAsync(ownerId, id, entry.Choice ?? false, cancellationToken);
}