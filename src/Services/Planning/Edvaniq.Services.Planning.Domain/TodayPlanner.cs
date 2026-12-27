using Edvaniq.SharedKernel;

namespace Edvaniq.Services.Planning.Domain;

// one learning goal on its own, GoalsPlanner puts them together
public static class TodayPlanner
{
    // The size of a topic sizes doesn't name.
    public const int DefaultSize = 1;

    // LearningEngine starts a topic it knows at 50, even before the first answer. No entry at all means it hasn't heard
    // of the topic yet (TopicsChanged still on its way, or LearningEngine couldn't be asked), so nothing has been learned
    // there: the topic counts as weakest, and as new, so it gets no review before it was ever introduced.
    public const int MasteryOfATopicLearningEngineDoesNotKnow = 0;

    // Today is the study day of now, so 03:30 still plans yesterday. readyTopics: the topics whose question pool
    // Assessment calls ready (#374). Learn unit, quiz and check questions all draw from the pool, so any other topic
    // gets no block and doesn't take part in shortening either. Null when Assessment couldn't be asked: then every
    // topic is planned as before, a block that can't be practised yet beats no plan. Foundations: the topics with
    // subtopics (#909). Sizes: how much there is to learn per topic (#380), DefaultSize for one it doesn't name.
    public static TodayPlan Plan(
        IReadOnlyCollection<Guid> topicIds,
        IReadOnlyDictionary<Guid, TopicStanding> standings,
        DailyBudget budget,
        DateTime utcNow,
        IReadOnlySet<Guid>? readyTopics = null,
        IReadOnlySet<Guid>? foundations = null,
        IReadOnlyDictionary<Guid, int>? sizes = null) =>
        Week(topicIds, standings, budget, utcNow, readyTopics, foundations, sizes).Today;

    // The whole rolling week (#379): StudyPlanner.RollingDays days from today, one without blocks with an empty list.
    // Today's plan is its first day, so the two can never tell different stories.
    public static WeekPlan Week(
        IReadOnlyCollection<Guid> topicIds,
        IReadOnlyDictionary<Guid, TopicStanding> standings,
        DailyBudget budget,
        DateTime utcNow,
        IReadOnlySet<Guid>? readyTopics = null,
        IReadOnlySet<Guid>? foundations = null,
        IReadOnlyDictionary<Guid, int>? sizes = null) =>
        Week(
            new GoalToPlan(Guid.Empty, ExamDay: null, topicIds) { Foundations = foundations, Sizes = sizes },
            standings,
            budget.MinutesOn,
            StudyDay.Of(utcNow),
            readyTopics);

    // minutesOn is the goal's own share of the day
    public static WeekPlan Week(
        GoalToPlan goal,
        IReadOnlyDictionary<Guid, TopicStanding> standings,
        Func<DateOnly, int> minutesOn,
        DateOnly today,
        IReadOnlySet<Guid>? readyTopics)
    {
        ArgumentNullException.ThrowIfNull(goal);
        ArgumentNullException.ThrowIfNull(standings);

        if (goal.ExamDay <= today)
        {
            return WeekPlan.Of(today, StudyPlan.Empty, goal.ExamDay == today ? TodayPlanEmpty.ExamToday : TodayPlanEmpty.ExamOver);
        }

        if (goal.TopicIds.Count == 0)
        {
            return WeekPlan.Of(today, StudyPlan.Empty, TodayPlanEmpty.NoTopics);
        }

        var topics = TopicsOf(goal, standings, readyTopics);
        List<Guid> notReady = [.. goal.TopicIds.Except(topics.Select(topic => topic.TopicId)).Order()];
        if (topics.Count == 0)
        {
            return WeekPlan.Of(today, StudyPlan.Empty, TodayPlanEmpty.QuestionsPending) with { NotReady = notReady };
        }

        var week = StudyPlanner.Plan(topics, minutesOn, today, goal.ExamDay, goal.Fixed);
        return WeekPlan.Of(today, week, TodayPlanEmpty.AllMastered) with
        {
            Candidates = week.Candidates,
            Overbooked = week.Overbooked,
            Shortened = week.Shortened,
            NotReady = notReady,
        };
    }

    // false: minutes given to this goal would be lost
    public static bool HasWork(GoalToPlan goal, IReadOnlyDictionary<Guid, TopicStanding> standings, DateOnly today, IReadOnlySet<Guid>? readyTopics) =>
        !(goal.ExamDay <= today) && TopicsOf(goal, standings, readyTopics).Any(topic => topic.Weight > 0);

    private static List<TopicToPlan> TopicsOf(
        GoalToPlan goal, IReadOnlyDictionary<Guid, TopicStanding> standings, IReadOnlySet<Guid>? readyTopics) =>
        [.. goal.TopicIds
            .Distinct()
            .Select((id, rank) => ToPlan(id, standings) with
            {
                IsFoundation = goal.Foundations?.Contains(id) == true,
                Size = goal.Sizes?.GetValueOrDefault(id, DefaultSize) ?? DefaultSize,
                Rank = rank,
                IntroducedToday = goal.IntroducedToday?.Contains(id) == true,
                Past = goal.Pasts?.GetValueOrDefault(id) ?? TopicPast.None,
                HasTodaysReview = goal.TodaysReview == id,
            })
            .Where(topic => readyTopics?.Contains(topic.TopicId) != false)];

    public static DateOnly TodayOf(DateTime utcNow) => StudyDay.Of(utcNow);

    // Days from the study day to the exam (#382): 0 on its day, null without one or once it is over. Only Planning knows
    // the study day, so the client takes the number as it is.
    public static int? DaysToExam(DateOnly today, DateOnly? examDay) =>
        examDay is { } exam && exam >= today ? exam.DayNumber - today.DayNumber : null;

    // Mastery kept in 0 to 100, so a wrong value from outside can't break the plan. A state Planning doesn't know is
    // one LearningEngine worked out for a topic it knows, so it isn't new.
    private static TopicToPlan ToPlan(Guid topicId, IReadOnlyDictionary<Guid, TopicStanding> standings) =>
        standings.TryGetValue(topicId, out var standing)
            ? new TopicToPlan(
                topicId,
                DefaultSize,
                Math.Clamp(standing.Mastery, 0, 100),
                IsNew: IsNew(topicId, standings),
                IsWeakness: standing.State == TopicState.Weakness)
            {
                IsSecure = standing.State == TopicState.Secure,
            }
            : new TopicToPlan(topicId, DefaultSize, MasteryOfATopicLearningEngineDoesNotKnow, IsNew: true);

    // New exactly when LearningEngine says so or knows nothing of the topic, also when it couldn't be asked (#377).
    public static bool IsNew(Guid topicId, IReadOnlyDictionary<Guid, TopicStanding> standings)
    {
        ArgumentNullException.ThrowIfNull(standings);
        return !standings.TryGetValue(topicId, out var standing) || standing.State == TopicState.New;
    }
}

// The blocks of today in the order they come up. Empty says why there are none, null while there are blocks.
// Shortened: the topics that got no learn time in the week because it is too short (#370), by id. NotReady: the topics
// left out because their question pool isn't ready (#374), by id.
public sealed record TodayPlan(DateOnly StudyDay, IReadOnlyList<Block> Blocks, TodayPlanEmpty? Empty)
{
    public IReadOnlyList<Guid> Shortened { get; init; } = [];

    public IReadOnlyList<Guid> NotReady { get; init; } = [];
}

// The days of the rolling week from today on, each with its blocks, Days[0] is today. Empty and the lists as in
// TodayPlan, Empty for the whole week: null as soon as one day has blocks. EmptyDay: why a day has no blocks.
public sealed record WeekPlan(IReadOnlyList<DayPlan> Days, TodayPlanEmpty? Empty, TodayPlanEmpty EmptyDay)
{
    public IReadOnlyList<Guid> Shortened { get; init; } = [];

    public IReadOnlyList<Guid> NotReady { get; init; } = [];

    // as in StudyPlan
    public IReadOnlyList<Block> Candidates { get; init; } = [];

    // only for a single goal, GoalsWeek has them all
    public Overbooked? Overbooked { get; init; }

    public DateOnly StudyDay => Days[0].StudyDay;

    // up to the last day with blocks, once every exam is over only today
    public int DaysShown => Days.Where(day => day.Blocks.Count > 0).LastOrDefault() is { } last
        ? last.StudyDay.DayNumber - StudyDay.DayNumber + 1
        : EmptyDay is TodayPlanEmpty.ExamToday or TodayPlanEmpty.ExamOver ? 1 : Days.Count;

    public TodayPlan Today => new(StudyDay, Days[0].Blocks, Days[0].Blocks.Count == 0 ? EmptyDay : null)
    {
        Shortened = Shortened,
        NotReady = NotReady,
    };

    internal static WeekPlan Of(DateOnly today, StudyPlan plan, TodayPlanEmpty emptyDay)
    {
        var days = Enumerable.Range(0, StudyPlanner.RollingDays)
            .Select(offset => today.AddDays(offset))
            .Select(day => new DayPlan(day, plan.Days.FirstOrDefault(planned => planned.StudyDay == day)?.Blocks ?? []))
            .ToList();
        return new WeekPlan(days, days.Any(day => day.Blocks.Count > 0) ? null : emptyDay, emptyDay);
    }
}

public enum TodayPlanEmpty
{
    // The learning goal has no topics yet. The client points to adding material.
    NoTopics,

    // Every topic is at 100, nothing left to learn today.
    AllMastered,

    // There are topics, but none has a ready question pool yet, so none can be practised.
    QuestionsPending,

    // the exam day is no study day
    ExamToday,

    ExamOver,
}