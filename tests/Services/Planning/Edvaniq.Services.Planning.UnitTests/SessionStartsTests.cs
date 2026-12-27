using Edvaniq.BuildingBlocks.Application;
using Edvaniq.BuildingBlocks.Contracts;
using Edvaniq.Services.Planning.Application;
using Edvaniq.Services.Planning.Contracts;
using Edvaniq.Services.Planning.Domain;

using Microsoft.Extensions.Logging.Abstractions;

namespace Edvaniq.Services.Planning.UnitTests;

// #402: a session left on a deleted topic never blocks a start, not even after a lost insert
public sealed class SessionStartsTests
{
    private const string Alice = "alice";

    private static readonly Guid Topic = new("00000000-0000-0000-0000-00000000000a");
    private static readonly Guid Removed = new("00000000-0000-0000-0000-00000000000b");
    private static readonly DateTime Now = new(2026, 11, 16, 10, 0, 0, DateTimeKind.Utc);

    private readonly FakeSessions sessions = new();
    private readonly Outbox outbox = new();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LeftOnARemovedTopic_IsEndedOnce_AndTheNewOneStarts(bool bonus)
    {
        var left = SessionOn(Removed);
        sessions.Active = left;

        var start = await StartAsync(bonus);

        Assert.Equal((SessionStartResult.Started, Topic), (start.Result, start.Session!.TopicId));
        Assert.Equal(SessionOutcome.Aborted, left.Outcome);
        Assert.Equal(left.Id, Assert.IsType<SessionCompleted>(Assert.Single(outbox.Events)).SessionId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LostAgainstOneOnARemovedTopic_TriesOnceMore(bool bonus)
    {
        var winner = SessionOn(Removed);
        sessions.Winners.Enqueue(winner);

        var start = await StartAsync(bonus);

        Assert.Equal((SessionStartResult.Started, Topic), (start.Result, start.Session!.TopicId));
        Assert.Equal(SessionOutcome.Aborted, winner.Outcome);
        Assert.Equal(2, sessions.Adds);
    }

    [Fact]
    public async Task LostTwice_GivesUp()
    {
        sessions.Winners.Enqueue(SessionOn(Removed));
        sessions.Winners.Enqueue(SessionOn(Removed));

        await Assert.ThrowsAsync<InvalidOperationException>(() => StartAsync(bonus: false));

        Assert.Equal(2, sessions.Adds);
    }

    // Hidden is still known, its session comes back like any other
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OnAKnownTopic_ComesBack(bool hidden)
    {
        var running = SessionOn(Topic);
        sessions.Active = running;

        var start = await StartAsync(bonus: false, hidden);

        Assert.Equal((SessionStartResult.Existing, running.Id), (start.Result, start.Session!.Id));
        Assert.True(running.IsActive);
        Assert.Empty(outbox.Events);
    }

    // the other start changed the plan or finished the block before this one read it
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StartedElsewhereWhilePlanning_ComesBack(bool done)
    {
        var world = WorldWithCards();
        var block = (await world.Plans().TodayAsync(TestContext.Current.CancellationToken)).Blocks[0];
        var running = OnBlock(PlanWorld.DefaultGoal, Guid.NewGuid(), new DateOnly(2026, 11, 16), world.Topics[0].TopicId);
        if (done)
        {
            world.Finish(block);
        }

        world.WhilePlanning = () => sessions.Active = running;
        var start = await StartsOf(world).StartAsync(done ? block.Id : Guid.NewGuid(), TestContext.Current.CancellationToken);

        Assert.Equal((SessionStartResult.Existing, running.Id, 0), (start.Result, start.Session?.Id, sessions.Adds));
    }

    [Fact]
    public async Task BonusStartedElsewhereWhilePlanning_ComesBack()
    {
        var world = new PlanWorld { Now = Now, Standings = null };
        world.Topics.Add(KnownTopic.Create(PlanWorld.Owner, Topic, PlanWorld.DefaultGoal, false, false, 0, 1));
        var running = SessionOn(Topic);
        world.WhilePlanning = () => sessions.Active = running;

        var start = await StartsOf(world).StartBonusAsync(TestContext.Current.CancellationToken);

        Assert.Equal((SessionStartResult.Existing, running.Id), (start.Result, start.Session?.Id));
    }

    [Theory]
    [InlineData(false, SessionStartResult.BlockNotFound)]
    [InlineData(true, SessionStartResult.BlockDone)]
    public async Task WithoutARunningSession_TheReasonStays(bool done, SessionStartResult expected)
    {
        var world = WorldWithCards();
        var block = (await world.Plans().TodayAsync(TestContext.Current.CancellationToken)).Blocks[0];
        if (done)
        {
            world.Finish(block);
        }

        var start = await StartsOf(world).StartAsync(done ? block.Id : Guid.NewGuid(), TestContext.Current.CancellationToken);

        Assert.Equal((expected, null), (start.Result, start.Session));
    }

    // #1188: only the default goal may still have to be stored
    [Fact]
    public async Task EveryBlock_StartsASessionOfItsOwnGoal()
    {
        var world = new PlanWorld { Now = Now };
        world.AddTopic(world.AddGoal("Prüfung", new DateOnly(2026, 11, 23)));
        world.AddTopic(world.AddGoal("Frei"));
        world.AddTopic(PlanWorld.DefaultGoal);
        var starts = StartsOf(world);
        var blocks = (await world.Plans().TodayAsync(TestContext.Current.CancellationToken)).Blocks;
        Assert.Equal(3, blocks.Select(block => block.LearningGoalId).Distinct().Count());

        foreach (var block in blocks)
        {
            sessions.Active = null;
            var start = await starts.StartAsync(block.Id, TestContext.Current.CancellationToken);

            Assert.Equal((SessionStartResult.Started, block.LearningGoalId), (start.Result, start.Session!.LearningGoalId));
        }

        Assert.Equal(blocks.Count(block => block.LearningGoalId == PlanWorld.DefaultGoal), world.DefaultGoalCalls);
    }

    [Fact]
    public async Task BonusReview_BelongsToTheGoalOfItsTopic()
    {
        var world = new PlanWorld { Now = Now };
        world.AddTopic(PlanWorld.DefaultGoal, 60, TopicState.Weakness);
        var goal = world.AddGoal("Frei");
        var weakest = world.AddTopic(goal, 10, TopicState.Weakness);

        var start = await StartsOf(world).StartBonusAsync(TestContext.Current.CancellationToken);

        Assert.Equal((weakest, goal, 0), (start.Session!.TopicId, start.Session.LearningGoalId, world.DefaultGoalCalls));
    }

    // #458: whichever block of the goal comes first, the review gets the minutes of the review block
    [Theory]
    [InlineData(BlockKind.Review)]
    [InlineData(BlockKind.Learn)]
    public async Task FirstBlockOfTheDay_TakesTheReviewMinutes(BlockKind kind)
    {
        var world = WorldWithCards();

        var start = await StartFirstAsync(world, kind);

        Assert.Equal((10, 5), (start.Session!.Review!.CardLimit, start.Session.Review.Minutes));
    }

    [Fact]
    public async Task LearnBlock_AfterTheReviewIsDone_HasAnEmptyReview()
    {
        var world = WorldWithCards();
        var review = (await world.Plans().TodayAsync(TestContext.Current.CancellationToken)).Blocks.First(block => block.Block.Kind == BlockKind.Review);
        world.Done.Add(DoneBlock.Create(review.Id, PlanWorld.Owner, review.LearningGoalId, new DateOnly(2026, 11, 16), review.Block, Now));

        var start = await StartFirstAsync(world, BlockKind.Learn);

        Assert.Equal((0, 0), (start.Session!.Review!.CardLimit, world.ReviewCalls.Count));
    }

    [Fact]
    public async Task BlockStartedAgain_KeepsItsReview()
    {
        var world = WorldWithCards();
        var first = (await StartFirstAsync(world, BlockKind.Review)).Session!;
        first.Abort(Now.AddMinutes(1));
        sessions.Aborted = first;
        world.Due = DueCards.None;

        var again = (await StartFirstAsync(world, BlockKind.Review)).Session!;

        Assert.NotEqual(first.Id, again.Id);
        Assert.Equal((again.Id, 10), (again.Review!.SessionId, again.Review.CardLimit));
        Assert.Equal(first.Review!.CardTopicIds, again.Review.CardTopicIds);
    }

    // #459: the first block takes the review of the goal, the next one goes straight on
    [Theory]
    [InlineData(BlockKind.Learn, BlockKind.Review)]
    [InlineData(BlockKind.Review, BlockKind.Learn)]
    public async Task ReviewedInOneBlock_IsNotAskedForAgainInAnother(BlockKind first, BlockKind second)
    {
        var world = WorldWithCards();
        await ReviewInAsync(world, first);

        var start = await StartFirstAsync(world, second);

        Assert.Equal((0, 0, 0), (start.Session!.Review!.CardLimit, start.Session.Review.Minutes, world.ReviewCalls.Count));
    }

    [Fact]
    public async Task LeftWithinTheReview_LeavesTheTimeToTheNextBlock()
    {
        var world = WorldWithCards();
        var left = (await StartFirstAsync(world, BlockKind.Learn)).Session!;
        left.Abort(Now.AddMinutes(1));
        sessions.Others.Add(left);

        var start = await StartFirstAsync(world, BlockKind.Review);

        Assert.Equal((10, 5), (start.Session!.Review!.CardLimit, start.Session.Review.Minutes));
    }

    [Fact]
    public async Task BonusReviewAndAnotherGoal_TakeNothingFromTheReview()
    {
        var world = WorldWithCards();
        sessions.Others.Add(Passed(SessionOn(Topic), 10));
        sessions.Others.Add(Passed(OnBlock(world.AddGoal("Frei"), Guid.NewGuid(), new DateOnly(2026, 11, 16)), 10));

        Assert.Equal(10, (await StartFirstAsync(world, BlockKind.Review)).Session!.Review!.CardLimit);
    }

    // 04:00 in Berlin is 03:00 UTC in November
    [Theory]
    [InlineData(2, 59, 0)]
    [InlineData(3, 0, 10)]
    public async Task ReviewOfTheDayBefore_CountsUntilFourInTheMorning(int hour, int minute, int cards)
    {
        var world = WorldWithCards();
        world.Now = new DateTime(2026, 11, 17, hour, minute, 0, DateTimeKind.Utc);
        sessions.Others.Add(Passed(OnBlock(PlanWorld.DefaultGoal, Guid.NewGuid(), new DateOnly(2026, 11, 16)), 10));

        Assert.Equal(cards, (await StartFirstAsync(world, BlockKind.Review)).Session!.Review!.CardLimit);
    }

    [Fact]
    public async Task BrokenOffWithinTheReview_IsEmptyOnceAnotherBlockTookTheTime()
    {
        var world = WorldWithCards();
        var first = (await StartFirstAsync(world, BlockKind.Review)).Session!;
        first.Abort(Now.AddMinutes(1));
        sessions.Aborted = first;
        await ReviewInAsync(world, BlockKind.Learn);

        var again = (await StartFirstAsync(world, BlockKind.Review)).Session!;

        Assert.Equal((first.BlockId, 0), (again.BlockId, again.Review!.CardLimit));
    }

    // the cards rated in the session before come off the limit
    [Fact]
    public async Task BlockStartedAgain_NamesTheSessionsBefore()
    {
        var world = WorldWithCards();
        List<Guid> expected = [];
        for (var start = 0; start < Review.MaxSessions + 2; start++)
        {
            var session = (await StartFirstAsync(world, BlockKind.Review)).Session!;
            expected.Add(session.Id);
            Assert.Equal(expected.TakeLast(Review.MaxSessions), session.Review!.SessionIds);
            session.Abort(Now.AddMinutes(1));
            sessions.Aborted = session;
        }
    }

    [Fact]
    public async Task BonusReview_HasItsOwnTenMinutes()
    {
        var start = await StartsOf(WorldWithCards()).StartBonusAsync(TestContext.Current.CancellationToken);

        Assert.Equal((20, BonusReview.Minutes), (start.Session!.Review!.CardLimit, start.Session.Review.Minutes));
    }

    private static PlanWorld WorldWithCards()
    {
        var world = new PlanWorld { Now = Now };
        world.Due = new([new(world.AddTopic(PlanWorld.DefaultGoal), 50, 0)], 10);
        return world;
    }

    // starts the block and leaves it past the review
    private async Task ReviewInAsync(PlanWorld world, BlockKind kind)
    {
        var session = (await StartFirstAsync(world, kind)).Session!;
        Assert.Equal(5, session.Review!.Minutes);
        session.Advance(1, Now.AddMinutes(5));
        session.Abort(Now.AddMinutes(6));
        sessions.Others.Add(session);
        world.ReviewCalls.Clear();
    }

    private static Session OnBlock(Guid goal, Guid block, DateOnly day, Guid? topic = null) =>
        Session.Start(Guid.NewGuid(), PlanWorld.Owner, goal, day, new DayBlock(block, goal, new Block(topic ?? Topic, 10, BlockKind.Review), false), Now);

    private static Session Passed(Session session, int cards)
    {
        session.Attach(Review.Create(session.Id, session.OwnerId, 10, new ReviewContent(cards, [Topic], [], []), ReviewSources.None));
        session.Advance(1, Now);
        return session;
    }

    private async Task<SessionStart> StartFirstAsync(PlanWorld world, BlockKind kind)
    {
        var blocks = (await world.Plans().TodayAsync(TestContext.Current.CancellationToken)).Blocks;
        return await StartsOf(world).StartAsync(blocks.First(block => block.Block.Kind == kind && !block.Done).Id, TestContext.Current.CancellationToken);
    }

    private SessionStarts StartsOf(PlanWorld world)
    {
        var changes = new SessionChanges(sessions, world, outbox, world.Time, NullLogger<SessionChanges>.Instance);
        return new SessionStarts(sessions, changes, world, world.Plans(), world.Reviews(), world, world, world.Time, NullLogger<SessionStarts>.Instance);
    }

    private static Session SessionOn(Guid topic) =>
        Session.StartBonus(Guid.NewGuid(), Alice, LearningGoal.DefaultIdFor(Alice), Guid.NewGuid(), new DateOnly(2026, 11, 16), topic, Now.AddMinutes(-5));

    private async Task<SessionStart> StartAsync(bool bonus, bool hidden = false)
    {
        var time = new FixedTime();
        var topics = new FakeTopics(hidden);
        var doneBlocks = new NoDoneBlocks();
        var plans = new TodayPlans(
            new FakeGoals(), topics, new FakeMastery(), new FakePools(), new PlanWorld(), new FakeBudgets(), doneBlocks, new NoStartedBlocks(), new PlanWorld(), new PlanWorld(), new FakeUser(), time);
        var changes = new SessionChanges(sessions, doneBlocks, outbox, time, NullLogger<SessionChanges>.Instance);
        var starts = new SessionStarts(sessions, changes, topics, plans, new PlanWorld().Reviews(), new FakeGoals(), new FakeUser(), time, NullLogger<SessionStarts>.Instance);
        var cancellationToken = TestContext.Current.CancellationToken;
        if (bonus)
        {
            return await starts.StartBonusAsync(cancellationToken);
        }

        var today = await plans.TodayAsync(cancellationToken);
        return await starts.StartAsync(today.Blocks.FirstOrDefault()?.Id ?? Guid.NewGuid(), cancellationToken);
    }

    // A queued winner gets in right before the insert, as another start would
    private sealed class FakeSessions : ISessions
    {
        public Session? Active { get; set; }

        public Session? Aborted { get; set; }

        // stored like in the database, by day and goal
        public List<Session> Others { get; } = [];

        public Queue<Session> Winners { get; } = new();

        public int Adds { get; private set; }

        public Task<Session?> ActiveAsync(CancellationToken cancellationToken) => Task.FromResult(Active is { IsActive: true } ? Active : null);

        public Task<Session?> FindAsync(Guid id, CancellationToken cancellationToken) => Task.FromResult(Active?.Id == id ? Active : null);

        public Task<Session?> FindForChangeAsync(Guid id, CancellationToken cancellationToken) => FindAsync(id, cancellationToken);

        public Task<Session?> LastAbortedAsync(Guid blockId, CancellationToken cancellationToken) =>
            Task.FromResult(Aborted?.BlockId == blockId ? Aborted : null);

        public Task<IReadOnlyList<Session>> OnBlockAsync(Guid blockId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<Session>>(Active is null ? [] : [Active]);

        public Task<bool> TrySaveAsync(CancellationToken cancellationToken) => Task.FromResult(true);

        public Task<bool> AnyOfGoalAsync(Guid learningGoalId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<ReviewedBlock>> ReviewedOnAsync(DateOnly studyDay, Guid learningGoalId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ReviewedBlock>>(
            [
                .. Others
                    .Where(session => session.StudyDay == studyDay && session.LearningGoalId == learningGoalId && !session.IsBonus && session.CurrentStep > 0)
                    .Select(session => new ReviewedBlock(session.BlockId, session.Review!.Minutes)),
            ]);

        public Task<bool> TryAddAsync(Session session, CancellationToken cancellationToken)
        {
            Adds++;
            if (Winners.TryDequeue(out var winner))
            {
                Active = winner;
                return Task.FromResult(false);
            }

            Active = session;
            return Task.FromResult(true);
        }
    }

    private sealed class FakeTopics(bool hidden) : IKnownTopics
    {
        public Task<IReadOnlyList<KnownTopic>> ActiveAsync(string ownerId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<KnownTopic>>(hidden ? [] : [KnownTopic.Create(ownerId, Topic, LearningGoal.DefaultIdFor(ownerId), false, false, null, 1)]);

        public Task<TopicsSnapshot?> SnapshotAsync(string ownerId, Guid learningGoalId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<KnownTopic>> ListAsync(
            string ownerId, Guid learningGoalId, IReadOnlyCollection<Guid> topicIds, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<KnownTopic>>([KnownTopic.Create(ownerId, Topic, learningGoalId, hidden, false, null, 0)]);

        public void Add(TopicsSnapshot snapshot) => throw new NotSupportedException();

        public void Add(KnownTopic topic) => throw new NotSupportedException();

        public void Remove(KnownTopic topic) => throw new NotSupportedException();

        public void Remove(TopicsSnapshot snapshot) => throw new NotSupportedException();
    }

    private sealed class FakeMastery : IMasterySource
    {
        public Task<IReadOnlyDictionary<Guid, TopicStanding>?> OfAllTopicsAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyDictionary<Guid, TopicStanding>?>(new Dictionary<Guid, TopicStanding> { [Topic] = new(30, TopicState.Building) });
    }

    private sealed class FakePools : IQuestionPoolSource
    {
        public Task<IReadOnlySet<Guid>?> ReadyTopicsAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlySet<Guid>?>(new HashSet<Guid> { Topic });
    }

    private sealed class FakeGoals : ILearningGoals
    {
        public Task<LearningGoal> DefaultAsync(CancellationToken cancellationToken) => Task.FromResult(LearningGoal.CreateDefault(Alice, Now));

        public Task<LearningGoal> CreateAsync(LearningGoalFields fields, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<LearningGoal>> ListAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<LearningGoal>>([]);

        public Task<LearningGoal?> FindAsync(Guid id, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<LearningGoal?> FindForChangeAsync(Guid id, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<bool> TrySaveAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<Guid> DefaultIdAsync(CancellationToken cancellationToken) => Task.FromResult(LearningGoal.DefaultIdFor(Alice));

        public Task<LearningGoal?> FindWithDefaultAsync(Guid id, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class NoDoneBlocks : IDoneBlocks
    {
        public Task<IReadOnlyList<DoneBlock>> OnAsync(DateOnly studyDay, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<DoneBlock>>([]);

        public void Add(DoneBlock block) => throw new NotSupportedException();
    }

    private sealed class NoStartedBlocks : IStartedBlocks
    {
        public Task<IReadOnlyList<StartedBlock>> OnAsync(DateOnly studyDay, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<StartedBlock>>([]);

        public Task<IReadOnlySet<Guid>> GoalsAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlySet<Guid>>(new HashSet<Guid>());
    }

    private sealed class FakeBudgets : IDailyBudgets
    {
        public DailyBudget Default { get; } = DailyBudget.Uniform(30);

        public Task<DailyBudget> ForUserAsync(string ownerId, CancellationToken cancellationToken) => Task.FromResult(Default);

        public Task<DailyBudget?> StoredAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task SetAsync(DailyBudget budget, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class FakeUser : ICurrentUser
    {
        public string Id => Alice;
    }

    private sealed class Outbox : IEventOutbox
    {
        public List<IIntegrationEvent> Events { get; } = [];

        public void Add(IIntegrationEvent integrationEvent) => Events.Add(integrationEvent);
    }

    private sealed class FixedTime : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now;
    }
}