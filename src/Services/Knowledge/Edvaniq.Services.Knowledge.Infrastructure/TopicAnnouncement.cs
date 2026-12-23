using Edvaniq.BuildingBlocks.Application;
using Edvaniq.BuildingBlocks.Infrastructure;
using Edvaniq.BuildingBlocks.Messaging;
using Edvaniq.Services.Knowledge.Application;

using Microsoft.EntityFrameworkCore;

namespace Edvaniq.Services.Knowledge.Infrastructure;

internal sealed class TopicAnnouncement(KnowledgeDbContext db, TopicsChangedEvents changes) : ITopicAnnouncement
{
    private const int Tries = 5;

    public async Task<AnnouncementResult> AnnounceAllAsync(CancellationToken cancellationToken)
    {
        var goals = await db.Topics.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .Select(topic => new { topic.OwnerId, topic.LearningGoalId })
            .Distinct()
            .ToListAsync(cancellationToken);
        var announced = 0;
        foreach (var goal in goals)
        {
            if (await AnnounceAsync(goal.OwnerId, goal.LearningGoalId, cancellationToken))
            {
                announced++;
            }
        }

        return new(announced, goals.Count - announced);
    }

    // A change to the same goal wins, the next try reads the topics as they are then.
    private async Task<bool> AnnounceAsync(string ownerId, Guid learningGoalId, CancellationToken cancellationToken)
    {
        var hash = DeletedUser.HashOf(ownerId);
        for (var attempt = 1; ; attempt++)
        {
            db.ChangeTracker.Clear();

            // The receivers would store the topics of a deleted user again.
            if (await db.Set<DeletedUser>().AnyAsync(user => user.Hash == hash, cancellationToken))
            {
                return false;
            }

            await changes.AnnounceAsync(ownerId, learningGoalId, cancellationToken);
            try
            {
                await db.SaveChangesAsync(cancellationToken);
                return true;
            }
            catch (MessageNotReadyException) when (attempt < Tries)
            {
            }
        }
    }
}