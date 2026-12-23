using Edvaniq.BuildingBlocks.Application;
using Edvaniq.Services.Content.Application;
using Edvaniq.Services.Content.Domain;

using Microsoft.EntityFrameworkCore;

namespace Edvaniq.Services.Content.Infrastructure;

// The owner filter of ServiceDbContext limits every query to the caller's outlines.
internal sealed class TopicOutlines(
    ContentDbContext db, ICurrentUser currentUser, ITestDoubleCaller testDouble, TimeProvider time) : ITopicOutlines
{
    public Task<TopicOutline?> FindAsync(Guid id, CancellationToken cancellationToken) =>
        db.TopicOutlines.AsNoTracking().SingleOrDefaultAsync(outline => outline.Id == id, cancellationToken);

    public async Task<TopicOutline> RequestAsync(
        Guid learningGoalId, string subject, string? goal, int weeks, CancellationToken cancellationToken)
    {
        await db.RefuseDeletedGoalAsync(learningGoalId, cancellationToken);

        // One AI job per user at a time, a new request while one waits gets that one back
        if (await db.TopicOutlines.AsNoTracking().FirstOrDefaultAsync(item => item.Status == OutlineStatus.Pending, cancellationToken) is { } waiting)
        {
            return waiting;
        }

        var outline = TopicOutline.Request(
            currentUser.Id, learningGoalId, subject, goal, weeks, testDouble.UsesTestDouble, time.GetUtcNow().UtcDateTime);
        db.TopicOutlines.Add(outline);
        await db.SaveChangesAsync(cancellationToken);
        return outline;
    }
}