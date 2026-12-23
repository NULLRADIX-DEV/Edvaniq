using Edvaniq.BuildingBlocks.Application;
using Edvaniq.Services.LearningEngine.Application;
using Edvaniq.Services.LearningEngine.Domain;

using Microsoft.EntityFrameworkCore;

using MySql.Data.MySqlClient;

namespace Edvaniq.Services.LearningEngine.Infrastructure;

internal sealed class SelfAssessments(LearningEngineDbContext db, ICurrentUser currentUser, TimeProvider time) : ISelfAssessments
{
    private const int DuplicateKey = 1062;

    public async Task<IReadOnlyList<AssessedTopic>> ListAsync(Guid? learningGoalId, CancellationToken cancellationToken)
    {
        var topics = db.KnownTopics.AsNoTracking().Where(topic => !topic.Hidden);
        if (learningGoalId is { } goal)
        {
            topics = topics.Where(topic => topic.LearningGoalId == goal);
        }

        var topicIds = await topics.Select(topic => topic.TopicId).ToListAsync(cancellationToken);
        var ratings = await db.SelfAssessments.AsNoTracking()
            .Where(item => topicIds.Contains(item.TopicId))
            .ToDictionaryAsync(item => item.TopicId, item => item.Rating, cancellationToken);
        var locked = await LockedAsync(topicIds, cancellationToken);
        return
        [
            .. topicIds.Order().Select(id =>
                new AssessedTopic(id, ratings.TryGetValue(id, out var rating) ? rating : null, locked.Contains(id))),
        ];
    }

    public async Task<SelfAssessmentsSaved> SaveAsync(IReadOnlyDictionary<Guid, int> ratings, CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return await TrySaveAsync(ratings, cancellationToken);
            }
            catch (DbUpdateException exception) when (attempt == 0 && IsRace(exception))
            {
                // A second save or a deletion of the topic was faster
                db.ChangeTracker.Clear();
            }
        }
    }

    private async Task<SelfAssessmentsSaved> TrySaveAsync(IReadOnlyDictionary<Guid, int> ratings, CancellationToken cancellationToken)
    {
        Guid[] asked = [.. ratings.Keys.Order()];
        var known = (await db.KnownTopics.AsNoTracking()
                .Where(topic => asked.Contains(topic.TopicId))
                .Select(topic => topic.TopicId)
                .ToListAsync(cancellationToken))
            .ToHashSet();
        var locked = await LockedAsync(known, cancellationToken);
        var stored = await db.SelfAssessments
            .Where(item => known.Contains(item.TopicId))
            .ToDictionaryAsync(item => item.TopicId, cancellationToken);
        var now = time.GetUtcNow().UtcDateTime;
        foreach (var id in known.Except(locked))
        {
            if (stored.TryGetValue(id, out var assessment))
            {
                assessment.Change(ratings[id], now);
            }
            else
            {
                stored[id] = SelfAssessment.Create(currentUser.Id, id, ratings[id], now);
                db.SelfAssessments.Add(stored[id]);
            }
        }

        await db.SaveChangesAsync(cancellationToken);
        return new SelfAssessmentsSaved(
            [.. asked.Where(known.Contains).Select(id => new AssessedTopic(id, stored.GetValueOrDefault(id)?.Rating, locked.Contains(id)))],
            [.. asked.Where(id => !known.Contains(id))]);
    }

    // Any answer locks, counted or not. Expired ones left a carry
    private async Task<HashSet<Guid>> LockedAsync(IReadOnlyCollection<Guid> topicIds, CancellationToken cancellationToken)
    {
        var answered = await db.LearningRecords.AsNoTracking()
            .Where(record => topicIds.Contains(record.TopicId))
            .Select(record => record.TopicId)
            .Distinct()
            .ToListAsync(cancellationToken);
        var carried = await db.MasteryCarries.AsNoTracking()
            .Where(carry => topicIds.Contains(carry.TopicId))
            .Select(carry => carry.TopicId)
            .ToListAsync(cancellationToken);
        return [.. answered, .. carried];
    }

    private static bool IsRace(DbUpdateException exception) =>
        exception is DbUpdateConcurrencyException || exception.InnerException is MySqlException { Number: DuplicateKey };
}