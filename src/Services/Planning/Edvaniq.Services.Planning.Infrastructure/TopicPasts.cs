using Edvaniq.Services.Planning.Application;
using Edvaniq.Services.Planning.Domain;

using Microsoft.EntityFrameworkCore;

namespace Edvaniq.Services.Planning.Infrastructure;

// Through the owner filter, so a user only ever reads their own sessions.
internal sealed class TopicPasts(PlanningDbContext db) : ITopicPasts
{
    // a review counts once finished, a learn session only when it introduced the topic
    public async Task<IReadOnlyDictionary<Guid, TopicPast>> OfAllTopicsAsync(CancellationToken cancellationToken)
    {
        var days = await db.Sessions.AsNoTracking()
            .Where(session => (session.Kind == BlockKind.Learn && session.TopicIsNew
                    && (session.Outcome == SessionOutcome.Completed
                        || (session.Outcome == SessionOutcome.Aborted && session.CurrentStep > SessionSteps.IntroductionStep)))
                || (session.Kind == BlockKind.Review && session.Outcome == SessionOutcome.Completed))
            .GroupBy(session => new { session.TopicId, session.Kind })
            .Select(sessions => new
            {
                sessions.Key.TopicId,
                sessions.Key.Kind,
                First = sessions.Min(session => session.StudyDay),
                Last = sessions.Max(session => session.StudyDay),
            })
            .ToListAsync(cancellationToken);
        return days
            .GroupBy(entry => entry.TopicId)
            .ToDictionary(topic => topic.Key, topic => new TopicPast(
                topic.FirstOrDefault(entry => entry.Kind == BlockKind.Review)?.Last,
                topic.FirstOrDefault(entry => entry.Kind == BlockKind.Learn)?.First));
    }
}