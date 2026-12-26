using Edvaniq.BuildingBlocks.Infrastructure;
using Edvaniq.Services.Content.Application;
using Edvaniq.Services.Content.Domain;

using Microsoft.EntityFrameworkCore;

namespace Edvaniq.Services.Content.Infrastructure;

internal sealed class DeletedLearningGoals(ContentDbContext db, DocumentDeletion documents, TimeProvider time) : IDeletedLearningGoals
{
    public async Task DeleteAsync(string ownerId, Guid learningGoalId, bool deleteOwnCards, CancellationToken cancellationToken)
    {
        // The marker first, from here on nothing new gets in
        var marker = await FindAsync(ownerId, learningGoalId, cancellationToken)
            ?? await MarkAsync(ownerId, learningGoalId, deleteOwnCards, cancellationToken);
        if (!marker.Swept)
        {
            await RemoveAsync(marker, cancellationToken);
        }
    }

    public async Task<bool> IsSweptAsync(string ownerId, Guid learningGoalId, CancellationToken cancellationToken) =>
        await FindAsync(ownerId, learningGoalId, cancellationToken) is { Swept: true };

    public async Task<int> SweepAsync(string ownerId, Guid learningGoalId, CancellationToken cancellationToken)
    {
        if (await FindAsync(ownerId, learningGoalId, cancellationToken) is not { } marker)
        {
            return 0;
        }

        var removed = await RemoveAsync(marker, cancellationToken);
        marker.MarkSwept();
        db.DeletedLearningGoals.Update(marker);
        await db.SaveChangesAsync(cancellationToken);
        return removed;
    }

    private async Task<DeletedLearningGoal> MarkAsync(string ownerId, Guid learningGoalId, bool deleteOwnCards, CancellationToken cancellationToken)
    {
        var marker = DeletedLearningGoal.Of(ownerId, learningGoalId, time.GetUtcNow().UtcDateTime, deleteOwnCards);
        db.DeletedLearningGoals.Add(marker);
        await db.SaveChangesAsync(cancellationToken);
        return marker;
    }

    private async Task<int> RemoveAsync(DeletedLearningGoal marker, CancellationToken cancellationToken)
    {
        var (owner, goal) = (marker.OwnerId, marker.LearningGoalId);
        var ids = await db.Documents.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .Where(document => document.OwnerId == owner && document.LearningGoalId == goal)
            .OrderBy(document => document.CreatedAt)
            .Select(document => document.Id)
            .ToListAsync(cancellationToken);
        var removed = 0;
        foreach (var id in ids)
        {
            if (await documents.DeleteAsync(owner, id, marker.DeleteOwnCards, cancellationToken))
            {
                removed++;
            }
        }

        // Most went with their documents, this gets one asked for meanwhile
        await db.TopicSummaries.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .Where(summary => summary.OwnerId == owner && summary.LearningGoalId == goal)
            .ExecuteDeleteAsync(cancellationToken);
        await db.CardRequests.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .Where(request => request.OwnerId == owner && request.LearningGoalId == goal)
            .ExecuteDeleteAsync(cancellationToken);
        await db.TopicOutlines.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .Where(outline => outline.OwnerId == owner && outline.LearningGoalId == goal)
            .ExecuteDeleteAsync(cancellationToken);
        await db.DemoGoals.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .Where(demo => demo.OwnerId == owner && demo.LearningGoalId == goal)
            .ExecuteDeleteAsync(cancellationToken);
        return removed;
    }

    private Task<DeletedLearningGoal?> FindAsync(string ownerId, Guid learningGoalId, CancellationToken cancellationToken) =>
        db.DeletedLearningGoals.IgnoreQueryFilters([ServiceDbContext.OwnerFilter]).AsNoTracking()
            .FirstOrDefaultAsync(goal => goal.OwnerId == ownerId && goal.LearningGoalId == learningGoalId, cancellationToken);
}