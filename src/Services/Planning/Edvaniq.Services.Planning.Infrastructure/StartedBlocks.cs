using Edvaniq.Services.Planning.Application;
using Edvaniq.Services.Planning.Domain;

using Microsoft.EntityFrameworkCore;

namespace Edvaniq.Services.Planning.Infrastructure;

// The owner filter leaves only the sessions of the user from the token
internal sealed class StartedBlocks(PlanningDbContext db) : IStartedBlocks
{
    public async Task<IReadOnlyList<StartedBlock>> OnAsync(DateOnly studyDay, CancellationToken cancellationToken) =>
        await db.Sessions.AsNoTracking()
            .Where(session => session.StudyDay == studyDay && !session.IsBonus)
            .OrderByDescending(session => session.StartedAt)
            .ThenBy(session => session.Id)
            .Select(session => new StartedBlock(
                session.BlockId, session.LearningGoalId, new Block(session.TopicId, session.Minutes, session.Kind)))
            .ToListAsync(cancellationToken);
}