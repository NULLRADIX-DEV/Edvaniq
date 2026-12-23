using Edvaniq.BuildingBlocks.Application;
using Edvaniq.Services.Flashcards.Domain;
using Edvaniq.Services.Knowledge.Contracts;

namespace Edvaniq.Services.Flashcards.Application;

// If two states arrive at once the later save fails and the broker delivers it again.
public sealed class TopicsChangedHandler(IKnownTopics topics, IDeletedTopics deletedTopics, TimeProvider time) : IIntegrationEventHandler<TopicsChanged>
{
    public async Task HandleAsync(TopicsChanged integrationEvent, CancellationToken cancellationToken)
    {
        var (owner, goal, changedAt) = (integrationEvent.UserId, integrationEvent.LearningGoalId, integrationEvent.ChangedAt);

        // Counts in an outdated state too, Knowledge never gives the id of a deleted topic again.
        var deleted = integrationEvent.DeletedTopics ?? [];
        foreach (var topic in deleted)
        {
            await deletedTopics.DeleteAsync(owner, topic.TopicId, topic.DeleteOwnCards, time.GetUtcNow().UtcDateTime, cancellationToken);
        }

        var snapshot = await topics.SnapshotAsync(owner, goal, cancellationToken);
        if (snapshot is null)
        {
            topics.Add(TopicsSnapshot.Create(owner, goal, changedAt));
        }
        else if (snapshot.IsOlderThan(changedAt))
        {
            snapshot.MoveTo(changedAt);
        }
        else
        {
            return;
        }

        var hidden = integrationEvent.HiddenTopicIds.ToHashSet();
        var current = integrationEvent.TopicIds.Concat(hidden).ToHashSet();

        // An older state of the goal a topic moved away from may still name it.
        current.ExceptWith(deleted.Select(topic => topic.TopicId));
        current.ExceptWith(await deletedTopics.AmongAsync(owner, current, cancellationToken));
        var known = await topics.ListAsync(owner, goal, current, cancellationToken);
        foreach (var topic in known)
        {
            if (current.Contains(topic.TopicId))
            {
                topic.Update(goal, hidden.Contains(topic.TopicId), changedAt);
            }
            else if (topic.LearningGoalId == goal && topic.IsOlderThan(changedAt))
            {
                // A topic Knowledge named after this state stays.
                topics.Remove(topic);
            }
        }

        foreach (var id in current.Except(known.Select(topic => topic.TopicId)))
        {
            topics.Add(KnownTopic.Create(owner, id, goal, hidden.Contains(id), changedAt));
        }
    }
}