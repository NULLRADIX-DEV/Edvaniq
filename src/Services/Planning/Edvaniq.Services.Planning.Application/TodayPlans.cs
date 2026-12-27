using Edvaniq.BuildingBlocks.Application;
using Edvaniq.Services.Planning.Domain;

namespace Edvaniq.Services.Planning.Application;

// one plan for all learning goals, with a single query to each other service
public sealed class TodayPlans(
    ILearningGoals learningGoals,
    IKnownTopics knownTopics,
    IMasterySource masteries,
    IQuestionPoolSource questionPools,
    ICardSource cards,
    IDailyBudgets budgets,
    IDoneBlocks doneBlocks,
    IStartedBlocks startedBlocks,
    ITopicPasts topicPasts,
    IKeptPlans keptPlans,
    ICurrentUser currentUser,
    TimeProvider time)
{
    private const int Attempts = 3;

    public async Task<TodayPlanResult> TodayAsync(CancellationToken cancellationToken) =>
        (await WeekAsync(cancellationToken)).Today;

    // asks Flashcards too, that makes three calls at once and a request may not have more
    public async Task<TodayPlanResult> TodayWithCardsAsync(CancellationToken cancellationToken) =>
        (await WeekAsync(withCards: true, cancellationToken)).Today;

    // always seven days, WeekPlans cuts them for the list
    public Task<WeekPlanResult> WeekAsync(CancellationToken cancellationToken) => WeekAsync(withCards: false, cancellationToken);

    private async Task<WeekPlanResult> WeekAsync(bool withCards, CancellationToken cancellationToken)
    {
        var owner = currentUser.Id;
        Answers? answers = null;
        for (var attempt = 1; ; attempt++)
        {
            // read first, a goal or topic deleted from here on makes the save fail
            var kept = await keptPlans.ReadAsync(owner, TodayPlanner.TodayOf(time.GetUtcNow().UtcDateTime), cancellationToken);
            (var week, var next, answers) = await WorkOutAsync(owner, kept, withCards, answers, cancellationToken);
            if (next is null || next.SaysTheSameAs(kept) || attempt == Attempts || await keptPlans.TryStoreAsync(owner, next, cancellationToken))
            {
                return week;
            }
        }
    }

    // Next is null when there is nothing to keep
    private async Task<(WeekPlanResult Week, KeptPlan? Next, Answers? Answers)> WorkOutAsync(
        string owner, KeptPlan kept, bool withCards, Answers? answers, CancellationToken cancellationToken)
    {
        var stored = await learningGoals.ListAsync(cancellationToken);
        var topics = await knownTopics.ActiveAsync(owner, cancellationToken);
        var open = stored.Where(goal => !goal.IsCompleted).ToList();

        // nothing but completed goals: they stay in as the reason for the empty plan
        var goals = GoalsOf(await learningGoals.DefaultIdAsync(cancellationToken), open.Count > 0 ? open : stored, stored, topics);

        var anyTopic = goals.Any(goal => goal.TopicIds.Count > 0);
        if (anyTopic)
        {
            answers ??= await AskAsync(withCards, cancellationToken);
        }

        var (mastery, ready, due) = (anyTopic ? answers : null) ?? new Answers(null, null, null);

        var now = time.GetUtcNow().UtcDateTime;
        var studyDay = TodayPlanner.TodayOf(now);
        var done = await doneBlocks.OnAsync(studyDay, cancellationToken);

        // topics that can be learned today, a started block on any other one is dropped
        var usable = TopicsOf(goals.Where(goal => !(goal.ExamDay <= studyDay)), ready);
        var started = (await startedBlocks.OnAsync(studyDay, cancellationToken))
            .Where(block => usable.GetValueOrDefault(block.Block.TopicId) == block.LearningGoalId)
            .ToList();

        var pasts = await topicPasts.OfAllTopicsAsync(cancellationToken);
        goals =
        [
            .. goals.Select(goal => goal with
            {
                IntroducedToday = DayBlocks.IntroducedToday(goal.LearningGoalId, studyDay, done),
                Pasts = pasts,
                TodaysReview = DayBlocks.TodaysReview(goal.LearningGoalId, studyDay, done, started),
            }),
        ];

        var budget = await budgets.ForUserAsync(owner, cancellationToken);
        var standings = mastery ?? new Dictionary<Guid, TopicStanding>();
        var input = new PlanInput(
            owner,
            now,
            goals,
            mastery,
            ready,
            budget,
            done,
            started,
            await startedBlocks.GoalsAsync(cancellationToken),
            SourcesAnswered: !anyTopic || (mastery is not null && ready is not null));
        var plan = FixedDays.Of(input, kept);
        var week = plan.Week;

        var examDays = goals.ToDictionary(goal => goal.LearningGoalId, goal => goal.ExamDay);
        List<WeekDayBlocks> days =
        [
            FixedDay(plan.Kept.Days[0], plan.Today, examDays),
            FixedDay(plan.Kept.Days[1], plan.Tomorrow, examDays),
            .. week.Days.Skip(2).Select(day => new WeekDayBlocks(day.StudyDay, DayBlocks.Of(owner, day)))
                .Select(day => day with { Reasons = ReasonsOf(day, mastery, examDays) }),
        ];

        // the bonus is voluntary and stays possible on the exam day
        var forBonus = TopicsOf(goals.Where(goal => !(goal.ExamDay < studyDay)), ready);
        var bonus = BonusReview.TopicOf(forBonus.Keys, standings, []);
        var today = new TodayPlanResult(
            week.Plan.Today,
            days[0].Blocks,
            MasteryAvailable: !anyTopic || mastery is not null,
            QuestionPoolsAvailable: !anyTopic || ready is not null,
            NextBlockId: NextBlock.Of(
                days[0].Blocks, started.Select(block => block.Id).ToHashSet(), started.FirstOrDefault(block => block.Running)?.Id)?.Id)
        {
            Reasons = days[0].Reasons,
            Standings = standings,
            Goals = open,
            Minutes = goals.ToDictionary(
                goal => goal.LearningGoalId,
                goal => days[0].Blocks.Where(block => block.LearningGoalId == goal.LearningGoalId).Sum(block => block.Block.Minutes)),
            Overbooked = mastery is null ? new Dictionary<Guid, Overbooked>() : week.Overbooked,
            GoalOfTopic = topics.ToDictionary(topic => topic.TopicId, topic => topic.LearningGoalId),
            Cards = anyTopic ? due : DueCards.None,
            CardsToReview = ReviewCards.Of(
                due ?? DueCards.None, goals.Where(goal => !(goal.ExamDay <= studyDay)).SelectMany(goal => goal.TopicIds), mastery).Count,
            Bonus = bonus is { } topic ? new BonusTopic(topic, forBonus[topic]) : null,
        };
        var nothingYet = kept.Version == 0 && plan.Kept.Goals.Count == 0;
        return (new WeekPlanResult(today, week.Plan, days), input.SourcesAnswered && !nothingYet ? plan.Kept : null, answers);
    }

    private async Task<Answers> AskAsync(bool withCards, CancellationToken cancellationToken)
    {
        // No shared cancellation: one failing never stops the other.
        var masteryCall = OrNullAsync(() => masteries.OfAllTopicsAsync(cancellationToken), cancellationToken);
        var poolsCall = OrNullAsync(() => questionPools.ReadyTopicsAsync(cancellationToken), cancellationToken);
        var cardsCall = withCards ? OrNullAsync(() => cards.DueAsync(cancellationToken), cancellationToken) : Task.FromResult<DueCards?>(null);
        await Task.WhenAll(masteryCall, poolsCall, cardsCall);
        return new Answers(await masteryCall, await poolsCall, await cardsCall);
    }

    private static WeekDayBlocks FixedDay(KeptDay day, IReadOnlyList<DayBlock> blocks, Dictionary<Guid, DateOnly?> examDays)
    {
        var reasons = new Dictionary<Guid, BlockReason>();
        foreach (var block in day.Blocks)
        {
            if (BlockReasons.Of(block.Reason, examDays.GetValueOrDefault(block.LearningGoalId), day.StudyDay) is { } reason)
            {
                reasons[block.Id] = reason;
            }
        }

        return new WeekDayBlocks(day.StudyDay, blocks) { Reasons = reasons };
    }

    // the default goal is planned too while nobody has taken it over
    private static List<GoalToPlan> GoalsOf(
        Guid defaultGoal, IReadOnlyList<LearningGoal> planned, IReadOnlyList<LearningGoal> stored, IReadOnlyList<KnownTopic> topics)
    {
        var examDays = planned.ToDictionary(goal => goal.Id, goal => goal.ExamDate);
        if (stored.All(goal => goal.Id != defaultGoal))
        {
            examDays.Add(defaultGoal, null);
        }

        var topicsOf = topics.ToLookup(topic => topic.LearningGoalId);
        return
        [
            .. examDays.Select(goal => new GoalToPlan(goal.Key, goal.Value, [.. topicsOf[goal.Key].Select(topic => topic.TopicId)])
            {
                Foundations = topicsOf[goal.Key].Where(topic => topic.IsFoundation).Select(topic => topic.TopicId).ToHashSet(),
                Sizes = topicsOf[goal.Key].ToDictionary(topic => topic.TopicId, topic => topic.Size),
            }),
        ];
    }

    private static Dictionary<Guid, BlockReason> ReasonsOf(
        WeekDayBlocks day, IReadOnlyDictionary<Guid, TopicStanding>? mastery, Dictionary<Guid, DateOnly?> examDays)
    {
        var reasons = new Dictionary<Guid, BlockReason>();
        foreach (var block in day.Blocks)
        {
            if (BlockReasons.Of(block, mastery, examDays.GetValueOrDefault(block.LearningGoalId), day.StudyDay) is { } reason)
            {
                reasons[block.Id] = reason;
            }
        }

        return reasons;
    }

    // the goal of each topic that can be practised
    private static Dictionary<Guid, Guid> TopicsOf(IEnumerable<GoalToPlan> goals, IReadOnlySet<Guid>? ready) =>
        goals
            .SelectMany(goal => goal.TopicIds.Select(topic => (Topic: topic, Goal: goal.LearningGoalId)))
            .Where(entry => ready?.Contains(entry.Topic) != false)
            .ToDictionary(entry => entry.Topic, entry => entry.Goal);

    // The sources answer null when their service is down. Should one throw anyway, it counts the same, unless the
    // request itself was cancelled.
    private static async Task<T?> OrNullAsync<T>(Func<Task<T?>> call, CancellationToken cancellationToken) where T : class
    {
        try
        {
            return await call();
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    // null from a service that is down
    private sealed record Answers(IReadOnlyDictionary<Guid, TopicStanding>? Mastery, IReadOnlySet<Guid>? Ready, DueCards? Due);
}

// Today: what TodayAsync answers. Days: the blocks with ids of every day of the week, Days[0] are Today.Blocks.
public sealed record WeekPlanResult(TodayPlanResult Today, WeekPlan Plan, IReadOnlyList<WeekDayBlocks> Days);

public sealed record WeekDayBlocks(DateOnly StudyDay, IReadOnlyList<DayBlock> Blocks)
{
    // by block id, for today and tomorrow the one from when the block was planned
    public IReadOnlyDictionary<Guid, BlockReason> Reasons { get; init; } = new Dictionary<Guid, BlockReason>();
}

// Blocks has the done and started ones too, Plan is only the fresh part
public sealed record TodayPlanResult(
    TodayPlan Plan,
    IReadOnlyList<DayBlock> Blocks,
    bool MasteryAvailable,
    bool QuestionPoolsAvailable,
    Guid? NextBlockId)
{
    // #381: judged on Blocks, so on what the plan shows.
    public DailyGoalState DailyGoal => Domain.DailyGoal.Of(Blocks);

    // as in WeekDayBlocks
    public IReadOnlyDictionary<Guid, BlockReason> Reasons { get; init; } = new Dictionary<Guid, BlockReason>();

    public IReadOnlyDictionary<Guid, TopicStanding> Standings { get; init; } = new Dictionary<Guid, TopicStanding>();

    // the goals the user created and hasn't completed, never a default goal nobody took over
    public IReadOnlyList<LearningGoal> Goals { get; init; } = [];

    // of each goal's blocks today, done ones included
    public IReadOnlyDictionary<Guid, int> Minutes { get; init; } = new Dictionary<Guid, int>();

    // empty while LearningEngine doesn't answer, every topic would look new
    public IReadOnlyDictionary<Guid, Overbooked> Overbooked { get; init; } = new Dictionary<Guid, Overbooked>();

    // active topics only, with or without questions
    public IReadOnlyDictionary<Guid, Guid> GoalOfTopic { get; init; } = new Dictionary<Guid, Guid>();

    // null: not asked for or no answer
    public DueCards? Cards { get; init; }

    // what the reviews may take today, none of a goal from its exam day on
    public int CardsToReview { get; init; }

    // null while no exam lies ahead
    public DateOnly? NextExam => Goals.Where(goal => goal.ExamDate >= Plan.StudyDay).Min(goal => goal.ExamDate);

    // null when no topic fits
    public BonusTopic? Bonus { get; init; }

    public bool IsNew(Guid topicId) => TodayPlanner.IsNew(topicId, Standings);
}

public sealed record BonusTopic(Guid TopicId, Guid LearningGoalId);