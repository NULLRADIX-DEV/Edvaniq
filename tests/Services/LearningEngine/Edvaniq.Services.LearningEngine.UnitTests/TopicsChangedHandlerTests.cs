using Edvaniq.Services.Knowledge.Contracts;
using Edvaniq.Services.LearningEngine.Application;
using Edvaniq.Services.LearningEngine.Domain;

using Microsoft.Extensions.Logging.Abstractions;

using DeletedTopic = Edvaniq.Services.Knowledge.Contracts.DeletedTopic;

namespace Edvaniq.Services.LearningEngine.UnitTests;

// The handler keeps the topic ids of the newest state of a learning goal and nothing else.
public class TopicsChangedHandlerTests
{
    private static readonly Guid Goal = Guid.NewGuid();
    private static readonly DateTime First = new(2026, 11, 11, 9, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task FirstState_AddsItsTopics_AndRemembersIt()
    {
        var store = new FakeKnownTopics();
        var (a, b) = (Guid.NewGuid(), Guid.NewGuid());

        await HandleAsync(store, Changed(First, [a, b]));

        Assert.Equal([(a, false), (b, false)], store.Topics.Select(topic => (topic.TopicId, topic.Hidden)));
        Assert.All(store.Topics, topic => Assert.Equal(("alice", Goal), (topic.OwnerId, topic.LearningGoalId)));
        Assert.Equal(First, Assert.Single(store.Snapshots).ChangedAt);
    }

    [Fact]
    public async Task NewerState_AddsNewTopics_DropsGoneOnes_AndMarksHiddenOnes()
    {
        var store = new FakeKnownTopics();
        var (kept, gone, hidden, added) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await HandleAsync(store, Changed(First, [kept, gone, hidden]));

        await HandleAsync(store, Changed(First.AddSeconds(1), [kept, added], [hidden]));

        Assert.Equal(
            [(kept, false), (hidden, true), (added, false)],
            store.Topics.Select(topic => (topic.TopicId, topic.Hidden)));
        Assert.Equal(First.AddSeconds(1), Assert.Single(store.Snapshots).ChangedAt);
    }

    // #390: one topic hidden, shown again, then gone. Hidden and shown keep it known, so its records still count.
    [Fact]
    public async Task Topic_HiddenThenShownThenGone()
    {
        var store = new FakeKnownTopics();
        var (topic, other) = (Guid.NewGuid(), Guid.NewGuid());
        await HandleAsync(store, Changed(First, [topic, other]));

        await HandleAsync(store, Changed(First.AddSeconds(1), [other], [topic]));
        Assert.Equal([(topic, true), (other, false)], store.Topics.Select(known => (known.TopicId, known.Hidden)));

        await HandleAsync(store, Changed(First.AddSeconds(2), [topic, other]));
        Assert.Equal([(topic, false), (other, false)], store.Topics.Select(known => (known.TopicId, known.Hidden)));

        await HandleAsync(store, Changed(First.AddSeconds(3), [other]));
        Assert.Equal([(other, false)], store.Topics.Select(known => (known.TopicId, known.Hidden)));
    }

    // The same event under a new message id, and an older state that arrives late.
    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task StateNotNewer_ChangesNothing(int seconds)
    {
        var store = new FakeKnownTopics();
        var known = Guid.NewGuid();
        await HandleAsync(store, Changed(First, [known]));

        await HandleAsync(store, Changed(First.AddSeconds(seconds), [Guid.NewGuid()]));

        Assert.Equal([known], store.Topics.Select(topic => topic.TopicId));
        Assert.Equal(First, Assert.Single(store.Snapshots).ChangedAt);
    }

    // Knowledge can announce a state again for a service that came later (#498).
    [Fact]
    public async Task SameStateWithANewerTime_ChangesNoTopic()
    {
        var store = new FakeKnownTopics();
        var (shown, hidden) = (Guid.NewGuid(), Guid.NewGuid());
        await HandleAsync(store, Changed(First, [shown], [hidden]));
        var before = store.Topics.ToList();

        await HandleAsync(store, Changed(First.AddDays(1), [shown], [hidden]));

        Assert.Equal(before, store.Topics);
        Assert.Equal([(shown, false), (hidden, true)], store.Topics.Select(topic => (topic.TopicId, topic.Hidden)));
    }

    // The column keeps microseconds, so the redelivered event must not count as newer than what was stored.
    [Fact]
    public async Task StateWithinTheSameMicrosecond_IsNoNewerState()
    {
        var store = new FakeKnownTopics();
        var known = Guid.NewGuid();
        await HandleAsync(store, Changed(First.AddTicks(5), [known]));

        await HandleAsync(store, Changed(First.AddTicks(9), [Guid.NewGuid()]));

        Assert.Equal([known], store.Topics.Select(topic => topic.TopicId));
    }

    [Fact]
    public async Task TopicOfAnotherGoal_MovesWithTheEvent_AndStaysWhenTheOldGoalForgetsIt()
    {
        var store = new FakeKnownTopics();
        var other = Guid.NewGuid();
        var topic = Guid.NewGuid();
        await HandleAsync(store, Changed(First, [topic], goal: other));

        await HandleAsync(store, Changed(First.AddSeconds(1), [topic]));
        await HandleAsync(store, Changed(First.AddSeconds(2), [], goal: other));

        Assert.Equal(Goal, Assert.Single(store.Topics).LearningGoalId);
    }

    [Fact]
    public async Task StateOfAnotherUser_LeavesTheTopicsOfTheFirstAlone()
    {
        var store = new FakeKnownTopics();
        var ofAlice = Guid.NewGuid();
        await HandleAsync(store, Changed(First, [ofAlice]));

        await HandleAsync(store, Changed(First, [Guid.NewGuid()]) with { UserId = "bob" });

        Assert.Equal(2, store.Topics.Count);
        Assert.Equal(2, store.Snapshots.Count);
        Assert.Contains(store.Topics, topic => (topic.OwnerId, topic.TopicId) == ("alice", ofAlice));
    }

    // Newer, the same and outdated
    [Theory]
    [InlineData(1)]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task DeletedTopics_AreRemoved_WhateverTheStateIsWorth(int seconds)
    {
        var store = new FakeKnownTopics();
        var deleted = new FakeDeletedTopics();
        var gone = Guid.NewGuid();
        await HandleAsync(store, Changed(First, [Guid.NewGuid()]));

        await HandleAsync(store, Changed(First.AddSeconds(seconds), []) with { DeletedTopics = [new DeletedTopic(gone, false)] }, deleted);

        Assert.Equal([("alice", gone)], deleted.Removed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TopicOnlyMissing_IsNotRemoved(bool emptyList)
    {
        var store = new FakeKnownTopics();
        var deleted = new FakeDeletedTopics();
        await HandleAsync(store, Changed(First, [Guid.NewGuid()]));

        await HandleAsync(store, Changed(First.AddSeconds(1), []) with { DeletedTopics = emptyList ? [] : null }, deleted);

        Assert.Empty(store.Topics);
        Assert.Empty(deleted.Removed);
    }

    // A late state of the goal it once belonged to
    [Fact]
    public async Task DeletedTopic_IsNotKnownAgain()
    {
        var store = new FakeKnownTopics();
        var (deleted, hidden, kept) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());

        await HandleAsync(store, Changed(First, [deleted, kept], [hidden]), new FakeDeletedTopics(deleted, hidden));

        Assert.Equal(kept, Assert.Single(store.Topics).TopicId);
    }

    private static TopicsChanged Changed(DateTime changedAt, Guid[] topicIds, Guid[]? hidden = null, Guid? goal = null) =>
        new("alice", goal ?? Goal, changedAt, topicIds, hidden ?? []);

    private static Task HandleAsync(FakeKnownTopics store, TopicsChanged integrationEvent, FakeDeletedTopics? deleted = null) =>
        new TopicsChangedHandler(store, deleted ?? new FakeDeletedTopics(), NullLogger<TopicsChangedHandler>.Instance).HandleAsync(integrationEvent, TestContext.Current.CancellationToken);

    private sealed class FakeKnownTopics : IKnownTopics
    {
        public List<KnownTopic> Topics { get; } = [];

        public List<TopicsSnapshot> Snapshots { get; } = [];

        public Task<TopicsSnapshot?> SnapshotAsync(string ownerId, Guid learningGoalId, CancellationToken cancellationToken) =>
            Task.FromResult(Snapshots.FirstOrDefault(snapshot => snapshot.OwnerId == ownerId && snapshot.LearningGoalId == learningGoalId));

        public Task<IReadOnlyList<KnownTopic>> ListAsync(
            string ownerId, Guid learningGoalId, IReadOnlyCollection<Guid> topicIds, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<KnownTopic>>(
                [.. Topics.Where(topic => topic.OwnerId == ownerId && (topic.LearningGoalId == learningGoalId || topicIds.Contains(topic.TopicId)))]);

        public Task<IReadOnlySet<Guid>> KnownAsync(string ownerId, IReadOnlyCollection<Guid> topicIds, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlySet<Guid>>(Topics.Where(topic => topic.OwnerId == ownerId && topicIds.Contains(topic.TopicId)).Select(topic => topic.TopicId).ToHashSet());

        public void Add(TopicsSnapshot snapshot) => Snapshots.Add(snapshot);

        public void Add(KnownTopic topic) => Topics.Add(topic);

        public void Remove(KnownTopic topic) => Topics.Remove(topic);
    }
}