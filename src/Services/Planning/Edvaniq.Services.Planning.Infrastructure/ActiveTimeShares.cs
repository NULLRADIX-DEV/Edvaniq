using Edvaniq.Services.Planning.Application;
using Edvaniq.Services.Planning.Domain;

using Microsoft.EntityFrameworkCore;

namespace Edvaniq.Services.Planning.Infrastructure;

// Through the owner filter, so a user only ever reads their own sessions.
internal sealed class ActiveTimeShares(PlanningDbContext db) : IActiveTimeShares
{
    public async Task<IReadOnlyList<ActiveTimeShare>> SinceAsync(DateTime utc, CancellationToken cancellationToken)
    {
        var rows = await db.Sessions.AsNoTracking()
            .Where(session => session.LastActivityAt >= utc)
            .Select(session => new { session.LastActivityAt, session.ActiveDayMilliseconds, session.ActiveWeekMilliseconds })
            .ToListAsync(cancellationToken);
        return [.. rows.Select(row => new ActiveTimeShare(
            row.LastActivityAt, new ActivePeriod(row.ActiveDayMilliseconds, row.ActiveWeekMilliseconds)))];
    }
}