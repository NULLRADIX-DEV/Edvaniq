using Edvaniq.BuildingBlocks.Infrastructure;
using Edvaniq.Services.LearningEngine.Application;
using Edvaniq.Services.LearningEngine.Domain;

using Microsoft.EntityFrameworkCore;

namespace Edvaniq.Services.LearningEngine.Infrastructure;

// No current user in a consumer or the sweep, every query names the owner
internal sealed class DeletedTopics(LearningEngineDbContext db, TimeProvider time) : IDeletedTopics
{
    public async Task<IReadOnlySet<Guid>> DeletedAsync(
        string ownerId, IReadOnlyCollection<Guid> topicIds, CancellationToken cancellationToken) =>
        (await db.DeletedTopics.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .Where(topic => topic.OwnerId == ownerId && topicIds.Contains(topic.TopicId))
            .Select(topic => topic.TopicId)
            .ToListAsync(cancellationToken))
        .ToHashSet();

    public async Task<int> RemoveAsync(string ownerId, IReadOnlyCollection<Guid> topicIds, CancellationToken cancellationToken)
    {
        var remembered = await DeletedAsync(ownerId, topicIds, cancellationToken);
        var now = time.GetUtcNow().UtcDateTime;
        db.DeletedTopics.AddRange(topicIds.Distinct().Except(remembered).Select(id => DeletedTopic.Of(ownerId, id, now)));

        var records = await db.LearningRecords.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .Where(record => record.OwnerId == ownerId && topicIds.Contains(record.TopicId)).ToListAsync(cancellationToken);
        var carries = await db.MasteryCarries.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .Where(carry => carry.OwnerId == ownerId && topicIds.Contains(carry.TopicId)).ToListAsync(cancellationToken);
        var introductions = await db.TopicIntroductions.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .Where(introduction => introduction.OwnerId == ownerId && topicIds.Contains(introduction.TopicId)).ToListAsync(cancellationToken);
        var known = await db.KnownTopics.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .Where(topic => topic.OwnerId == ownerId && topicIds.Contains(topic.TopicId)).ToListAsync(cancellationToken);
        var assessments = await db.SelfAssessments.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .Where(assessment => assessment.OwnerId == ownerId && topicIds.Contains(assessment.TopicId)).ToListAsync(cancellationToken);
        db.LearningRecords.RemoveRange(records);
        db.MasteryCarries.RemoveRange(carries);
        db.TopicIntroductions.RemoveRange(introductions);
        db.KnownTopics.RemoveRange(known);
        db.SelfAssessments.RemoveRange(assessments);
        return records.Count + carries.Count + introductions.Count + known.Count + assessments.Count
            + await RemoveFlagsAsync(ownerId, topicIds, cancellationToken);
    }

    public async Task<Guid?> RemainingTopicAsync(string ownerId, Guid itemId, CancellationToken cancellationToken) =>
        (await RemainingTopicsAsync(ownerId, [itemId], [], cancellationToken)).TryGetValue(itemId, out var topic) ? topic : null;

    // A card can have answers on a second topic, its flag moves there or they would count again
    private async Task<int> RemoveFlagsAsync(string ownerId, IReadOnlyCollection<Guid> topicIds, CancellationToken cancellationToken)
    {
        var flagged = await db.FlaggedItems.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .Where(item => item.OwnerId == ownerId && topicIds.Contains(item.TopicId)).ToListAsync(cancellationToken);
        if (flagged.Count == 0)
        {
            return 0;
        }

        var remaining = await RemainingTopicsAsync(ownerId, [.. flagged.Select(item => item.ItemId)], topicIds, cancellationToken);
        foreach (var item in flagged)
        {
            if (remaining.TryGetValue(item.ItemId, out var topic))
            {
                item.MoveTo(topic);
            }
            else
            {
                db.FlaggedItems.Remove(item);
            }
        }

        return flagged.Count(item => !remaining.ContainsKey(item.ItemId));
    }

    private async Task<Dictionary<Guid, Guid>> RemainingTopicsAsync(
        string ownerId, IReadOnlyCollection<Guid> itemIds, IReadOnlyCollection<Guid> goneTopicIds, CancellationToken cancellationToken)
    {
        var answers = await db.LearningRecords.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .Where(record => record.OwnerId == ownerId && itemIds.Contains(record.ItemId))
            .Select(record => new { record.ItemId, record.TopicId, record.AnsweredAt, record.AnswerId })
            .ToListAsync(cancellationToken);
        var gone = (await DeletedAsync(ownerId, [.. answers.Select(answer => answer.TopicId).Distinct()], cancellationToken))
            .Concat(goneTopicIds)
            .ToHashSet();
        return answers
            .Where(answer => !gone.Contains(answer.TopicId))
            .GroupBy(answer => answer.ItemId)
            .ToDictionary(item => item.Key, item => item.MaxBy(answer => (answer.AnsweredAt, answer.AnswerId))!.TopicId);
    }
}