using Edvaniq.Services.Planning.Application;
using Edvaniq.Services.Planning.Domain;

using Microsoft.EntityFrameworkCore;

namespace Edvaniq.Services.Planning.Infrastructure;

// Through the owner filter, so a user only ever reads their own sessions.
internal sealed class StartedBlocks(PlanningDbContext db) : IStartedBlocks
{
    public async Task<IReadOnlyList<StartedBlock>> OnAsync(DateOnly studyDay, CancellationToken cancellationToken) =>
        await db.Sessions.AsNoTracking()
            .Where(session => session.StudyDay == studyDay && !session.IsBonus)
            .OrderByDescending(session => session.StartedAt)
            .ThenBy(session => session.Id)
            .Select(session => new StartedBlock(
                session.BlockId, session.LearningGoalId, new Block(session.TopicId, session.Minutes, session.Kind))
            {
                Running = session.EndedAt == null,
            })
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlySet<Guid>> GoalsAsync(CancellationToken cancellationToken) =>
        await db.Sessions.AsNoTracking()
            .Where(session => db.KnownTopics.Any(topic => topic.TopicId == session.TopicId && topic.LearningGoalId == session.LearningGoalId))
            .Select(session => session.LearningGoalId)
            .Distinct()
            .ToHashSetAsync(cancellationToken);
}