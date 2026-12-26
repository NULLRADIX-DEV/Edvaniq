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
    ICurrentUser currentUser,
    TimeProvider time)
{
    public async Task<TodayPlanResult> TodayAsync(CancellationToken cancellationToken) =>
        (await WeekAsync(cancellationToken)).Today;

    // asks Flashcards too, that makes three calls at once and a request may not have more
    public async Task<TodayPlanResult> TodayWithCardsAsync(CancellationToken cancellationToken) =>
        (await WeekAsync(withCards: true, cancellationToken)).Today;

    // The rolling week (#379). Today is exactly TodayAsync, the later days are the fresh plan with ids, nothing is done
    // there yet.
    public Task<WeekPlanResult> WeekAsync(CancellationToken cancellationToken) => WeekAsync(withCards: false, cancellationToken);

    private async Task<WeekPlanResult> WeekAsync(bool withCards, CancellationToken cancellationToken)
    {
        var owner = currentUser.Id;
        var stored = await learningGoals.ListAsync(cancellationToken);
        var topics = await knownTopics.ActiveAsync(owner, cancellationToken);
        var open = stored.Where(goal => !goal.IsCompleted).ToList();

        // nothing but completed goals: they stay in as the reason for the empty plan
        var goals = GoalsOf(await learningGoals.DefaultIdAsync(cancellationToken), open.Count > 0 ? open : stored, stored, topics);

        IReadOnlyDictionary<Guid, TopicStanding>? mastery = null;
        IReadOnlySet<Guid>? ready = null;
        DueCards? due = null;
        var anyTopic = goals.Any(goal => goal.TopicIds.Count > 0);
        if (anyTopic)
        {
            // No shared cancellation: one failing never stops the other.
            var masteryCall = OrNullAsync(() => masteries.OfAllTopicsAsync(cancellationToken), cancellationToken);
            var poolsCall = OrNullAsync(() => questionPools.ReadyTopicsAsync(cancellationToken), cancellationToken);
            var cardsCall = withCards ? OrNullAsync(() => cards.DueAsync(cancellationToken), cancellationToken) : Task.FromResult<DueCards?>(null);
            await Task.WhenAll(masteryCall, poolsCall, cardsCall);
            (mastery, ready, due) = (await masteryCall, await poolsCall, await cardsCall);
        }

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
        var week = GoalsPlanner.Week(goals, standings, budget, now, ready);

        List<WeekDayBlocks> days =
        [
            new WeekDayBlocks(studyDay, DayBlocks.Today(owner, studyDay, week.Today, standings, done, started, budget.MinutesOn(studyDay))),
            .. week.Days.Skip(1).Select(day => new WeekDayBlocks(day.StudyDay, DayBlocks.Of(owner, day))),
        ];
        var examDays = goals.ToDictionary(goal => goal.LearningGoalId, goal => goal.ExamDay);
        days = [.. days.Select(day => day with { Reasons = ReasonsOf(day, mastery, examDays) })];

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
            Minutes = week.Today.ToDictionary(goal => goal.Day.LearningGoalId, goal => goal.Day.Minutes),
            Overbooked = mastery is null ? new Dictionary<Guid, Overbooked>() : week.Overbooked,
            GoalOfTopic = topics.ToDictionary(topic => topic.TopicId, topic => topic.LearningGoalId),
            Cards = anyTopic ? due : DueCards.None,
            CardsToReview = ReviewCards.Of(
                due ?? DueCards.None, goals.Where(goal => !(goal.ExamDay <= studyDay)).SelectMany(goal => goal.TopicIds), mastery).Count,
            Bonus = bonus is { } topic ? new BonusTopic(topic, forBonus[topic]) : null,
        };
        return new WeekPlanResult(today, week.Plan, days);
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
}

// Today: what TodayAsync answers. Days: the blocks with ids of every day of the week, Days[0] are Today.Blocks.
public sealed record WeekPlanResult(TodayPlanResult Today, WeekPlan Plan, IReadOnlyList<WeekDayBlocks> Days);

public sealed record WeekDayBlocks(DateOnly StudyDay, IReadOnlyList<DayBlock> Blocks)
{
    // by block id, a done block has none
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

    // each goal's share of today, done blocks included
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