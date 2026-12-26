using Edvaniq.BuildingBlocks.Infrastructure;
using Edvaniq.Services.Knowledge.Application;
using Edvaniq.Services.Knowledge.Contracts;
using Edvaniq.Services.Knowledge.Domain;

using Microsoft.EntityFrameworkCore;

namespace Edvaniq.Services.Knowledge.Infrastructure;

internal sealed class DeletedLearningGoals(KnowledgeDbContext db, ITopicState state, TopicsChangedEvents changes, TimeProvider time) : IDeletedLearningGoals
{
    public Task<bool> IsDeletedAsync(string ownerId, Guid learningGoalId, CancellationToken cancellationToken) =>
        Markers(ownerId, learningGoalId).AnyAsync(cancellationToken);

    public async Task<bool> DeleteAsync(string ownerId, Guid learningGoalId, bool deleteOwnCards, CancellationToken cancellationToken)
    {
        // Topics without a goal share the empty id, they belong to no goal anyone could delete
        ArgumentOutOfRangeException.ThrowIfEqual(learningGoalId, Guid.Empty);
        if (await IsDeletedAsync(ownerId, learningGoalId, cancellationToken))
        {
            return false;
        }

        // Even without topics, an analysis running right now has to lose
        await state.TouchAsync(ownerId, learningGoalId, cancellationToken);
        db.DeletedLearningGoals.Add(DeletedLearningGoal.Of(ownerId, learningGoalId, time.GetUtcNow().UtcDateTime, deleteOwnCards));
        await RemoveTopicsAsync(ownerId, learningGoalId, deleteOwnCards, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return true;
    }

    public Task<bool> IsSweptAsync(string ownerId, Guid learningGoalId, CancellationToken cancellationToken) =>
        Markers(ownerId, learningGoalId).AnyAsync(goal => goal.Swept, cancellationToken);

    public async Task<int> SweepAsync(string ownerId, Guid learningGoalId, CancellationToken cancellationToken)
    {
        if (await Markers(ownerId, learningGoalId).FirstOrDefaultAsync(cancellationToken) is not { } marker)
        {
            return 0;
        }

        var removed = await RemoveTopicsAsync(ownerId, learningGoalId, marker.DeleteOwnCards, cancellationToken);
        marker.MarkSwept();
        await db.SaveChangesAsync(cancellationToken);
        return removed;
    }

    // Sections and terms go with their topic by cascade
    private async Task<int> RemoveTopicsAsync(string ownerId, Guid learningGoalId, bool deleteOwnCards, CancellationToken cancellationToken)
    {
        var topics = await db.Topics.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .Where(topic => topic.OwnerId == ownerId && topic.LearningGoalId == learningGoalId)
            .ToListAsync(cancellationToken);
        if (topics.Count == 0)
        {
            return 0;
        }

        db.Topics.RemoveRange(topics);
        var deleted = topics.Select(topic => new DeletedTopic(topic.Id, deleteOwnCards)).ToList();
        await changes.AnnounceAsync(ownerId, learningGoalId, deleted, cancellationToken);
        return topics.Count;
    }

    private IQueryable<DeletedLearningGoal> Markers(string ownerId, Guid learningGoalId) =>
        db.DeletedLearningGoals.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .Where(goal => goal.OwnerId == ownerId && goal.LearningGoalId == learningGoalId);
}