using Edvaniq.Services.Assessment.Application;

using Microsoft.EntityFrameworkCore;

namespace Edvaniq.Services.Assessment.Infrastructure;

// No query here mentions the owner: the filter of ServiceDbContext adds it to every one of them.
internal sealed class QuestionPools(AssessmentDbContext db) : IQuestionPools
{
    public async Task<TopicPool?> FindAsync(Guid topicId, CancellationToken cancellationToken)
    {
        if (!await db.KnownTopics.AnyAsync(topic => topic.TopicId == topicId, cancellationToken))
        {
            return null;
        }

        var questions = await db.PlayableQuestions.CountAsync(question => question.TopicId == topicId, cancellationToken);
        return new TopicPool(topicId, questions);
    }

    // Two queries however many topics: the topics, then the count of questions per topic at once.
    public async Task<IReadOnlyList<TopicPool>> ListAsync(Guid? learningGoalId, CancellationToken cancellationToken)
    {
        var topics = db.KnownTopics.AsNoTracking();
        if (learningGoalId is { } goal)
        {
            topics = topics.Where(topic => topic.LearningGoalId == goal);
        }

        return await CountAsync(await topics.Select(topic => topic.TopicId).ToListAsync(cancellationToken), cancellationToken);
    }

    public async Task<IReadOnlyList<TopicPool>?> ListTopLevelAsync(Guid learningGoalId, CancellationToken cancellationToken)
    {
        var topics = await db.KnownTopics.AsNoTracking()
            .Where(topic => topic.LearningGoalId == learningGoalId && !topic.Hidden && topic.IsTopLevel != false)
            .Select(topic => new { topic.TopicId, topic.IsTopLevel })
            .ToListAsync(cancellationToken);
        return topics.Any(topic => topic.IsTopLevel is null)
            ? null
            : await CountAsync([.. topics.Select(topic => topic.TopicId)], cancellationToken);
    }

    private async Task<IReadOnlyList<TopicPool>> CountAsync(List<Guid> topicIds, CancellationToken cancellationToken)
    {
        if (topicIds.Count == 0)
        {
            return [];
        }

        var counts = await db.PlayableQuestions
            .Where(question => question.TopicId != null && topicIds.Contains(question.TopicId.Value))
            .GroupBy(question => question.TopicId!.Value)
            .Select(group => new { TopicId = group.Key, Questions = group.Count() })
            .ToDictionaryAsync(group => group.TopicId, group => group.Questions, cancellationToken);
        return [.. topicIds.Order().Select(id => new TopicPool(id, counts.GetValueOrDefault(id)))];
    }
}