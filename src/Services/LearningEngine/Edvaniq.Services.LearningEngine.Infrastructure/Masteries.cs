using Edvaniq.Services.LearningEngine.Application;
using Edvaniq.Services.LearningEngine.Domain;

using Microsoft.EntityFrameworkCore;

namespace Edvaniq.Services.LearningEngine.Infrastructure;

// No query here mentions the owner: the filter of ServiceDbContext adds it to every one of them. The carry of a topic
// stands in for its expired records (#365).
internal sealed class Masteries(LearningEngineDbContext db, TimeProvider time) : IMasteries
{
    public async Task<TopicMastery?> FindAsync(Guid topicId, CancellationToken cancellationToken)
    {
        if (!await db.KnownTopics.AnyAsync(topic => topic.TopicId == topicId, cancellationToken))
        {
            return null;
        }

        var records = await db.LearningRecords.AsNoTracking()
            .Where(record => record.TopicId == topicId)
            .ToListAsync(cancellationToken);
        var introduction = await db.TopicIntroductions.AsNoTracking()
            .SingleOrDefaultAsync(item => item.TopicId == topicId, cancellationToken);
        var carry = await db.MasteryCarries.AsNoTracking()
            .SingleOrDefaultAsync(item => item.TopicId == topicId, cancellationToken);
        var assessment = await db.SelfAssessments.AsNoTracking()
            .SingleOrDefaultAsync(item => item.TopicId == topicId, cancellationToken);
        var excluded = await ExcludedAsync(cancellationToken);
        var standing = TopicStates.Assess(
            records, introduction, time.GetUtcNow().UtcDateTime, StartValue.Of(assessment), carry, excluded);
        return new TopicMastery(topicId, standing.Mastery, standing.State, LearningRecord.Latest(records, carry));
    }

    public async Task<IReadOnlyList<TopicMastery>> ListAsync(Guid? learningGoalId, CancellationToken cancellationToken)
    {
        var topics = await LoadAsync(learningGoalId, cancellationToken);
        var now = time.GetUtcNow().UtcDateTime;
        return
        [
            .. topics.Ids.Order().Select(id =>
            {
                var carry = topics.Carries.GetValueOrDefault(id);
                var standing = TopicStates.Assess(
                    topics.Records[id], topics.Introductions.GetValueOrDefault(id), now, topics.StartOf(id), carry, topics.Excluded);
                return new TopicMastery(id, standing.Mastery, standing.State, LearningRecord.Latest(topics.Records[id], carry));
            }),
        ];
    }

    public async Task<IReadOnlyList<DecayedTopicMastery>> DecayedAsync(Guid learningGoalId, CancellationToken cancellationToken)
    {
        var topics = await LoadAsync(learningGoalId, cancellationToken);
        var now = time.GetUtcNow().UtcDateTime;
        return
        [
            .. topics.Ids
                .Select(id => (Id: id, Decayed: TopicStates.Decayed(
                    topics.Records[id],
                    topics.Introductions.GetValueOrDefault(id),
                    now,
                    topics.StartOf(id),
                    topics.Carries.GetValueOrDefault(id),
                    topics.Excluded)))
                .Where(topic => topic.Decayed is not null)
                .Select(topic => new DecayedTopicMastery(topic.Id, topic.Decayed!))
                .OrderBy(topic => topic.Standing.Mastery)
                .ThenBy(topic => topic.TopicId),
        ];
    }

    public async Task<WeakAndSecureTopics> WeakAndSecureAsync(Guid? learningGoalId, CancellationToken cancellationToken)
    {
        var topics = await LoadAsync(learningGoalId, cancellationToken);
        var now = time.GetUtcNow().UtcDateTime;
        return WeakAndSecure.Of(topics.Ids.Select(id => (id, TopicStates.Assess(
            topics.Records[id],
            topics.Introductions.GetValueOrDefault(id),
            now,
            topics.StartOf(id),
            topics.Carries.GetValueOrDefault(id),
            topics.Excluded))));
    }

    public async Task<LearningStatistics> StatisticsAsync(CancellationToken cancellationToken)
    {
        var topics = await LoadAsync(learningGoalId: null, cancellationToken);
        var now = time.GetUtcNow().UtcDateTime;
        return LearningStatistics.Of(
            topics.Ids.Select(id => (id, TopicStates.Assess(
                topics.Records[id],
                topics.Introductions.GetValueOrDefault(id),
                now,
                topics.StartOf(id),
                topics.Carries.GetValueOrDefault(id),
                topics.Excluded), topics.Records[id])),
            topics.Excluded);
    }

    public async Task<MasteryChanges> ChangesAsync(
        IReadOnlyCollection<Guid> topicIds,
        DateTime from,
        DateTime to,
        IReadOnlyCollection<Guid> answerIds,
        ExpectedCardReviews cardReviews,
        CancellationToken cancellationToken)
    {
        // Count before loading, or a record arriving in between counts without being in the mastery
        var arrived = answerIds.Count == 0
            ? 0
            : await db.LearningRecords.AsNoTracking().CountAsync(record => answerIds.Contains(record.AnswerId), cancellationToken);
        var missingCardReviews = await MissingAsync(cardReviews, cancellationToken);
        var topics = await LoadAsync(db.KnownTopics.AsNoTracking().Where(topic => topicIds.Contains(topic.TopicId)), cancellationToken);
        return new MasteryChanges(
            [
                .. topics.Ids.Order().Select(id =>
                {
                    var introduction = topics.Introductions.GetValueOrDefault(id);
                    var carry = topics.Carries.GetValueOrDefault(id);
                    return new TopicChange(
                        id,
                        MasteryChange.At(topics.Records[id], introduction, from, carry, topics.Excluded, topics.StartOf(id)),
                        MasteryChange.At(topics.Records[id], introduction, to, carry, topics.Excluded, topics.StartOf(id)),
                        introduction is not null);
                }),
            ],
            answerIds.Count - arrived,
            missingCardReviews);
    }

    // Flagged cards count too. More than expected is fine, a deleted card takes its ratings along.
    private async Task<int> MissingAsync(ExpectedCardReviews expected, CancellationToken cancellationToken) =>
        expected.Count == 0
            ? 0
            : Math.Max(0, expected.Count - await db.LearningRecords.AsNoTracking().CountAsync(
                record => record.Rating != null && record.SessionId != null && expected.SessionIds.Contains(record.SessionId.Value),
                cancellationToken));

    // The lists of a goal or of all topics leave a hidden topic out (#390). Its records stay, so it comes back with its
    // mastery once it is shown again. ChangesAsync isn't filtered: a session's result tells what happened then.
    private Task<LoadedTopics> LoadAsync(Guid? learningGoalId, CancellationToken cancellationToken)
    {
        var topics = db.KnownTopics.AsNoTracking().Where(topic => !topic.Hidden);
        if (learningGoalId is { } goal)
        {
            topics = topics.Where(topic => topic.LearningGoalId == goal);
        }

        return LoadAsync(topics, cancellationToken);
    }

    // Six queries however many topics
    private async Task<LoadedTopics> LoadAsync(IQueryable<KnownTopic> topics, CancellationToken cancellationToken)
    {
        var topicIds = await topics.Select(topic => topic.TopicId).ToListAsync(cancellationToken);
        if (topicIds.Count == 0)
        {
            return new LoadedTopics([], Enumerable.Empty<LearningRecord>().ToLookup(record => record.TopicId), [], [], [], []);
        }

        var records = (await db.LearningRecords.AsNoTracking()
                .Where(record => topicIds.Contains(record.TopicId))
                .ToListAsync(cancellationToken))
            .ToLookup(record => record.TopicId);
        var introductions = await db.TopicIntroductions.AsNoTracking()
            .Where(item => topicIds.Contains(item.TopicId))
            .ToDictionaryAsync(item => item.TopicId, cancellationToken);
        var carries = await db.MasteryCarries.AsNoTracking()
            .Where(item => topicIds.Contains(item.TopicId))
            .ToDictionaryAsync(item => item.TopicId, cancellationToken);
        var assessments = await db.SelfAssessments.AsNoTracking()
            .Where(item => topicIds.Contains(item.TopicId))
            .ToDictionaryAsync(item => item.TopicId, cancellationToken);
        return new LoadedTopics(topicIds, records, introductions, carries, assessments, await ExcludedAsync(cancellationToken));
    }

    // All of the user's, a card can move to another topic and leave its answers behind
    private async Task<Dictionary<Guid, DateTime>> ExcludedAsync(CancellationToken cancellationToken) =>
        FlaggedItem.Exclusions(await db.FlaggedItems.AsNoTracking().ToListAsync(cancellationToken));

    private sealed record LoadedTopics(
        List<Guid> Ids,
        ILookup<Guid, LearningRecord> Records,
        Dictionary<Guid, TopicIntroduction> Introductions,
        Dictionary<Guid, MasteryCarry> Carries,
        Dictionary<Guid, SelfAssessment> Assessments,
        Dictionary<Guid, DateTime> Excluded)
    {
        public double StartOf(Guid topicId) => StartValue.Of(Assessments.GetValueOrDefault(topicId));
    }
}