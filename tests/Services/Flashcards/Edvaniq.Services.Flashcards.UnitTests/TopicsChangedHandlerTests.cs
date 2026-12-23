using Edvaniq.Services.Flashcards.Application;
using Edvaniq.Services.Flashcards.Domain;
using Edvaniq.Services.Knowledge.Contracts;

namespace Edvaniq.Services.Flashcards.UnitTests;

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
        Assert.Equal([gone], store.Removed);
        Assert.Equal(First.AddSeconds(1), Assert.Single(store.Snapshots).ChangedAt);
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
        Assert.Empty(store.Removed);
    }

    // The column only keeps microseconds.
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
        Assert.Empty(store.Removed);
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

    // Knowledge named the topic after the state was made, when the user added a card.
    [Fact]
    public async Task TopicNamedAfterTheState_IsNeitherRemovedNorChanged()
    {
        var store = new FakeKnownTopics();
        var (missing, hidden) = (Guid.NewGuid(), Guid.NewGuid());
        store.Add(KnownTopic.Create("alice", missing, Goal, false, First.AddSeconds(1)));
        store.Add(KnownTopic.Create("alice", hidden, Goal, false, First.AddSeconds(1)));

        await HandleAsync(store, Changed(First, [], [hidden]));

        Assert.Equal([(missing, false), (hidden, false)], store.Topics.Select(topic => (topic.TopicId, topic.Hidden)));
        Assert.Empty(store.Removed);

        await HandleAsync(store, Changed(First.AddSeconds(2), [], [hidden]));

        Assert.Equal([(hidden, true)], store.Topics.Select(topic => (topic.TopicId, topic.Hidden)));
        Assert.Equal([missing], store.Removed);
    }

    // Outdated states of the topic's goal and of the goal it moved away from.
    [Fact]
    public async Task DeletedTopic_GoesInAnOutdatedStateToo_AndNeverComesBack()
    {
        var (store, deleted) = (new FakeKnownTopics(), new FakeDeletedTopics());
        var (gone, kept, other) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await HandleAsync(store, Changed(First, [kept]), deleted);

        await HandleAsync(store, Changed(First.AddSeconds(-1), []) with { DeletedTopics = [new(gone, true)] }, deleted);
        await HandleAsync(store, Changed(First, [gone], goal: other), deleted);

        Assert.Equal([("alice", gone, true)], deleted.Topics);
        Assert.Equal([kept], store.Topics.Select(topic => topic.TopicId));
        Assert.Equal(First, store.Snapshots.Single(snapshot => snapshot.LearningGoalId == Goal).ChangedAt);
    }

    // Moved, or Knowledge runs on an older state after a restore.
    [Fact]
    public async Task MissingTopic_IsNotDeleted()
    {
        var (store, deleted) = (new FakeKnownTopics(), new FakeDeletedTopics());
        await HandleAsync(store, Changed(First, [Guid.NewGuid()]), deleted);

        await HandleAsync(store, Changed(First.AddSeconds(1), []), deleted);

        Assert.Empty(store.Topics);
        Assert.Empty(deleted.Topics);
    }

    private static TopicsChanged Changed(DateTime changedAt, Guid[] topicIds, Guid[]? hidden = null, Guid? goal = null) =>
        new("alice", goal ?? Goal, changedAt, topicIds, hidden ?? []);

    private static Task HandleAsync(FakeKnownTopics store, TopicsChanged integrationEvent, FakeDeletedTopics? deleted = null) =>
        new TopicsChangedHandler(store, deleted ?? new FakeDeletedTopics(), TimeProvider.System).HandleAsync(integrationEvent, TestContext.Current.CancellationToken);

    internal sealed class FakeDeletedTopics : IDeletedTopics
    {
        public List<(string OwnerId, Guid TopicId, bool OwnCards)> Topics { get; } = [];

        public Task<bool> IsDeletedAsync(string ownerId, Guid topicId, CancellationToken cancellationToken) =>
            Task.FromResult(Topics.Any(topic => (topic.OwnerId, topic.TopicId) == (ownerId, topicId)));

        public Task<IReadOnlySet<Guid>> AmongAsync(string ownerId, IReadOnlyCollection<Guid> topicIds, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlySet<Guid>>(
                Topics.Where(topic => topic.OwnerId == ownerId && topicIds.Contains(topic.TopicId)).Select(topic => topic.TopicId).ToHashSet());

        public Task DeleteAsync(string ownerId, Guid topicId, bool ownCards, DateTime deletedAt, CancellationToken cancellationToken)
        {
            Topics.Add((ownerId, topicId, ownCards));
            return Task.CompletedTask;
        }
    }

    internal sealed class FakeKnownTopics : IKnownTopics
    {
        public List<KnownTopic> Topics { get; } = [];

        public List<TopicsSnapshot> Snapshots { get; } = [];

        public Task<TopicsSnapshot?> SnapshotAsync(string ownerId, Guid learningGoalId, CancellationToken cancellationToken) =>
            Task.FromResult(Snapshots.FirstOrDefault(snapshot => snapshot.OwnerId == ownerId && snapshot.LearningGoalId == learningGoalId));

        public Task<IReadOnlyList<KnownTopic>> ListAsync(
            string ownerId, Guid learningGoalId, IReadOnlyCollection<Guid> topicIds, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<KnownTopic>>(
                [.. Topics.Where(topic => topic.OwnerId == ownerId && (topic.LearningGoalId == learningGoalId || topicIds.Contains(topic.TopicId)))]);

        public void Add(TopicsSnapshot snapshot) => Snapshots.Add(snapshot);

        public void Add(KnownTopic topic) => Topics.Add(topic);

        public List<Guid> Removed { get; } = [];

        public void Remove(KnownTopic topic)
        {
            Topics.Remove(topic);
            Removed.Add(topic.TopicId);
        }
    }
}