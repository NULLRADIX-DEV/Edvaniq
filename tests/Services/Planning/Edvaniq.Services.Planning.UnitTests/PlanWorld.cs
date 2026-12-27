using Edvaniq.BuildingBlocks.Application;
using Edvaniq.Services.Planning.Application;
using Edvaniq.Services.Planning.Domain;

using Microsoft.Extensions.Logging.Abstractions;

namespace Edvaniq.Services.Planning.UnitTests;

// everything TodayPlans asks for, in memory
internal sealed class PlanWorld : ILearningGoals, IKnownTopics, IMasterySource, IQuestionPoolSource, IDailyBudgets, IDoneBlocks, IStartedBlocks, ICurrentUser,
    ICardSource, IMistakeSource, IDecayedTopicSource, ITopicPasts, IKeptPlans
{
    public const string Owner = "alice";

    public static readonly Guid DefaultGoal = LearningGoal.DefaultIdFor(Owner);

    public Guid DefaultId { get; set; } = DefaultGoal;

    public DateTime Now { get; set; } = new(2026, 11, 16, 10, 0, 0, DateTimeKind.Utc);

    public List<LearningGoal> Goals { get; } = [];

    public List<KnownTopic> Topics { get; } = [];

    public Dictionary<Guid, TopicStanding>? Standings { get; set; } = [];

    // null like a source that is down
    public HashSet<Guid>? Ready { get; set; } = [];

    public List<DoneBlock> Done { get; } = [];

    public List<StartedBlock> Started { get; } = [];

    // study days with a session that finished no block
    public HashSet<DateOnly> Begun { get; } = [];

    public Dictionary<Guid, TopicPast> Pasts { get; } = [];

    public KeptPlan Kept { get; set; } = KeptPlan.None;

    public int Stores { get; private set; }

    // every plan is worked out as if it were the first
    public bool Forgets { get; init; }

    // another request that stores first, runs once
    public Action? BeforeStoring { get; set; }

    // runs in the middle of a plan, like another request
    public Action? WhilePlanning { get; set; }

    public DailyBudget Default { get; set; } = DailyBudget.Uniform(30);

    public DueCards? Due { get; set; } = DueCards.None;

    public Dictionary<Guid, IReadOnlyList<Mistake>?> Mistakes { get; } = [];

    public Dictionary<Guid, IReadOnlyList<Guid>?> Decayed { get; } = [];

    public int CardCalls { get; private set; }

    // the goals mistakes and decayed topics were asked for
    public List<Guid> ReviewCalls { get; } = [];

    public int MasteryCalls { get; private set; }

    public int PoolCalls { get; private set; }

    public int DefaultGoalCalls { get; private set; }

    public string Id => Owner;

    public TimeProvider Time => new FixedTime(Now);

    public TodayPlans Plans() => new(this, this, this, this, this, this, this, this, this, this, this, Time);

    public SessionReviews Reviews() => new(this, this, NullLogger<SessionReviews>.Instance);

    public Guid AddGoal(string name, DateOnly? exam = null, Guid? id = null)
    {
        var fields = new LearningGoalFields(
            exam is null ? LearningGoalKind.FreeLearning : LearningGoalKind.ExamPreparation, name, null, exam, null, LearningGoalFields.DefaultOutputLanguage, null);
        var goal = LearningGoal.Create(id ?? Guid.NewGuid(), Owner, fields, Now);
        Goals.Add(goal);
        return goal.Id;
    }

    public void Complete(Guid goal)
    {
        if (!Goals.Single(entry => entry.Id == goal).Complete(Now))
        {
            throw new InvalidOperationException("The exam of this goal is not over.");
        }
    }

    public Guid AddTopic(Guid goal, int mastery = 20, TopicState state = TopicState.Building, bool ready = true, int size = 1)
    {
        var topic = KnownTopic.Create(Owner, Guid.NewGuid(), goal, false, false, Topics.Count, size);
        Topics.Add(topic);
        Standings![topic.TopicId] = new(mastery, state);
        if (ready)
        {
            Ready!.Add(topic.TopicId);
        }

        return topic.TopicId;
    }

    public Task<IReadOnlyList<LearningGoal>> ListAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<LearningGoal>>(Goals);

    public Task<LearningGoal> DefaultAsync(CancellationToken cancellationToken)
    {
        DefaultGoalCalls++;
        return Task.FromResult(LearningGoal.CreateDefault(Owner, Now));
    }

    public Task<IReadOnlyList<KnownTopic>> ActiveAsync(string ownerId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<KnownTopic>>([.. Topics.OrderBy(topic => topic.Rank)]);

    public Task<IReadOnlyList<KnownTopic>> ListAsync(
        string ownerId, Guid learningGoalId, IReadOnlyCollection<Guid> topicIds, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<KnownTopic>>([.. Topics.Where(topic => topic.LearningGoalId == learningGoalId || topicIds.Contains(topic.TopicId))]);

    public Task<IReadOnlyDictionary<Guid, TopicStanding>?> OfAllTopicsAsync(CancellationToken cancellationToken)
    {
        MasteryCalls++;
        return Task.FromResult<IReadOnlyDictionary<Guid, TopicStanding>?>(Standings);
    }

    public Task<IReadOnlySet<Guid>?> ReadyTopicsAsync(CancellationToken cancellationToken)
    {
        PoolCalls++;
        return Task.FromResult<IReadOnlySet<Guid>?>(Ready);
    }

    public Task<DueCards?> DueAsync(CancellationToken cancellationToken)
    {
        CardCalls++;
        return Task.FromResult(Due);
    }

    Task<IReadOnlyList<Mistake>?> IMistakeSource.OfGoalAsync(Guid learningGoalId, CancellationToken cancellationToken)
    {
        ReviewCalls.Add(learningGoalId);
        return Task.FromResult(Mistakes.GetValueOrDefault(learningGoalId, []));
    }

    Task<IReadOnlyList<Guid>?> IDecayedTopicSource.OfGoalAsync(Guid learningGoalId, CancellationToken cancellationToken)
    {
        ReviewCalls.Add(learningGoalId);
        return Task.FromResult(Decayed.GetValueOrDefault(learningGoalId, []));
    }

    public Task<DailyBudget> ForUserAsync(string ownerId, CancellationToken cancellationToken)
    {
        WhilePlanning?.Invoke();
        return Task.FromResult(Default);
    }

    Task<IReadOnlyList<DoneBlock>> IDoneBlocks.OnAsync(DateOnly studyDay, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<DoneBlock>>([.. Done.Where(block => block.StudyDay == studyDay)]);

    Task<IReadOnlyList<StartedBlock>> IStartedBlocks.OnAsync(DateOnly studyDay, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<StartedBlock>>(Started);

    public Task<IReadOnlySet<Guid>> GoalsAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlySet<Guid>>(Done.Select(block => block.LearningGoalId).Concat(Started.Select(block => block.LearningGoalId)).ToHashSet());

    public Task<KeptPlan> ReadAsync(string ownerId, DateOnly studyDay, CancellationToken cancellationToken) =>
        Task.FromResult(Kept with
        {
            Days = [.. Kept.Days.Where(day => day.StudyDay >= studyDay)],
            Past =
            [
                .. Kept.Days.Where(day => day.StudyDay < studyDay).Select(day => new PastDay(
                    day.StudyDay,
                    day.Blocks.Select(block => block.LearningGoalId).ToHashSet(),
                    Begun.Contains(day.StudyDay) || Done.Any(block => block.StudyDay == day.StudyDay))),
            ],
        });

    public Task<bool> TryStoreAsync(string ownerId, KeptPlan plan, CancellationToken cancellationToken)
    {
        var other = BeforeStoring;
        BeforeStoring = null;
        other?.Invoke();
        if (plan.Version != Kept.Version)
        {
            return Task.FromResult(false);
        }

        Kept = Forgets ? KeptPlan.None : plan with { Version = plan.Version + 1 };
        Stores++;
        return Task.FromResult(true);
    }

    Task<IReadOnlyDictionary<Guid, TopicPast>> ITopicPasts.OfAllTopicsAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<Guid, TopicPast>>(Pasts);

    // a finished session on the block
    public void Finish(DayBlock block)
    {
        var today = TodayPlanner.TodayOf(Now);
        Done.Add(DoneBlock.Create(block.Id, Owner, block.LearningGoalId, today, block.Block, Now));
        var past = Pasts.GetValueOrDefault(block.Block.TopicId, TopicPast.None);
        if (block.Block.Kind == BlockKind.Review)
        {
            Pasts[block.Block.TopicId] = past with { LastReview = today };
        }
        else if (Standings![block.Block.TopicId].State == TopicState.New)
        {
            Pasts[block.Block.TopicId] = past with { FirstLearned = past.FirstLearned ?? today };
        }
    }

    public Task<LearningGoal> CreateAsync(LearningGoalFields fields, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<LearningGoal?> FindAsync(Guid id, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<LearningGoal?> FindForChangeAsync(Guid id, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<LearningGoal?> FindWithDefaultAsync(Guid id, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<bool> TrySaveAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<Guid> DefaultIdAsync(CancellationToken cancellationToken) => Task.FromResult(DefaultId);

    public Task<TopicsSnapshot?> SnapshotAsync(string ownerId, Guid learningGoalId, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<DailyBudget?> StoredAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task SetAsync(DailyBudget budget, CancellationToken cancellationToken) => throw new NotSupportedException();

    public void Add(TopicsSnapshot snapshot) => throw new NotSupportedException();

    public void Add(KnownTopic topic) => throw new NotSupportedException();

    public void Remove(KnownTopic topic) => throw new NotSupportedException();

    public void Remove(TopicsSnapshot snapshot) => throw new NotSupportedException();

    public void Add(DoneBlock block) => throw new NotSupportedException();

    private sealed class FixedTime(DateTime now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}