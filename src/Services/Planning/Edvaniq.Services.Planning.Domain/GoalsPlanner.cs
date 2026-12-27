using Edvaniq.SharedKernel;

namespace Edvaniq.Services.Planning.Domain;

// pure function, the rules are in docs/architecture.md#tagesplan-über-alle-lernziele
public static class GoalsPlanner
{
    // most useful one first when nothing at all is planned
    private static readonly TodayPlanEmpty[] Reasons =
    [
        TodayPlanEmpty.ExamToday,
        TodayPlanEmpty.QuestionsPending,
        TodayPlanEmpty.AllMastered,
        TodayPlanEmpty.ExamOver,
        TodayPlanEmpty.NoTopics,
    ];

    public static GoalsWeek Week(
        IReadOnlyCollection<GoalToPlan> goals,
        IReadOnlyDictionary<Guid, TopicStanding> standings,
        DailyBudget budget,
        DateTime utcNow,
        IReadOnlySet<Guid>? readyTopics = null)
    {
        ArgumentNullException.ThrowIfNull(goals);
        ArgumentNullException.ThrowIfNull(standings);
        ArgumentNullException.ThrowIfNull(budget);

        var today = StudyDay.Of(utcNow);
        var sorted = goals.OrderBy(goal => goal.ExamDay ?? DateOnly.MaxValue).ThenBy(goal => goal.LearningGoalId).ToList();
        var sharing = sorted
            .Where(goal => TodayPlanner.HasWork(goal, standings, today, readyTopics))
            .Select(goal => new GoalToShare(goal.LearningGoalId, goal.ExamDay))
            .ToList();

        // each day has its own split, from an exam day on that goal's minutes go to the others
        var splits = new Dictionary<DateOnly, IReadOnlyDictionary<Guid, int>>();
        int ShareOf(GoalToPlan goal, DateOnly day)
        {
            if (!splits.TryGetValue(day, out var split))
            {
                splits[day] = split = BudgetSplit.Of(sharing, budget.MinutesOn(day), day);
            }

            return split.GetValueOrDefault(goal.LearningGoalId);
        }

        var weeks = sorted
            .Select(goal => (Goal: goal, Week: TodayPlanner.Week(goal, standings, day => ShareOf(goal, day), today, readyTopics)))
            .ToList();
        var days = Enumerable.Range(0, StudyPlanner.RollingDays)
            .Select(offset => new GoalsDay(
                today.AddDays(offset),
                [.. weeks.Select(entry => new GoalDay(
                    entry.Goal.LearningGoalId, entry.Week.Days[offset].Blocks, ShareOf(entry.Goal, today.AddDays(offset))))]))
            .ToList();

        var reason = Reasons.FirstOrDefault(reason => weeks.Any(entry => entry.Week.EmptyDay == reason), TodayPlanEmpty.NoTopics);
        var fixedDays = sorted.Select(goal => goal.Fixed.Count).DefaultIfEmpty().Max();
        var pickDay = today.AddDays(fixedDays);
        List<GoalCandidates> candidates =
        [
            .. weeks.Select(entry => new GoalCandidates(
                new GoalDay(entry.Goal.LearningGoalId, entry.Week.Candidates, ShareOf(entry.Goal, pickDay)), entry.Goal.ExamDay)),
        ];
        List<DayPlan> merged =
        [
            new DayPlan(
                today,
                fixedDays > 0
                    ? [.. days[0].Goals.SelectMany(goal => goal.Fresh)]
                    : [.. TodayPick.Of(candidates, standings, budget.MinutesOn(today), today).Select(entry => entry.Block)]),
            .. days.Skip(1).Select(day => new DayPlan(day.StudyDay, [.. day.Goals.SelectMany(goal => goal.Fresh).OrderBy(DayBlocks.PlaceOf)])),
        ];
        return new GoalsWeek(
            days,
            candidates,
            new WeekPlan(merged, merged.Any(day => day.Blocks.Count > 0) ? null : reason, reason)
            {
                Shortened = [.. weeks.SelectMany(entry => entry.Week.Shortened).Order()],
                NotReady = [.. weeks.SelectMany(entry => entry.Week.NotReady).Order()],
            })
        {
            Overbooked = weeks.Where(entry => entry.Week.Overbooked is not null).ToDictionary(entry => entry.Goal.LearningGoalId, entry => entry.Week.Overbooked!),
        };
    }
}

// TopicIds in the order of the material
public sealed record GoalToPlan(Guid LearningGoalId, DateOnly? ExamDay, IReadOnlyCollection<Guid> TopicIds)
{
    public IReadOnlySet<Guid>? Foundations { get; init; }

    public IReadOnlyDictionary<Guid, int>? Sizes { get; init; }

    public IReadOnlySet<Guid>? IntroducedToday { get; init; }

    public IReadOnlyDictionary<Guid, TopicPast>? Pasts { get; init; }

    // the topic of today's review once it is started or done
    public Guid? TodaysReview { get; init; }

    // the first days from today on, planned already, as many for every goal
    public IReadOnlyList<FixedDay> Fixed { get; init; } = [];
}

// Candidates is what the rule may choose from on the first day not fixed
public sealed record GoalsWeek(IReadOnlyList<GoalsDay> Days, IReadOnlyList<GoalCandidates> Candidates, WeekPlan Plan)
{
    // only the goals short of time
    public IReadOnlyDictionary<Guid, Overbooked> Overbooked { get; init; } = new Dictionary<Guid, Overbooked>();
}

public sealed record GoalsDay(DateOnly StudyDay, IReadOnlyList<GoalDay> Goals);

// Minutes is the goal's share of the day
public sealed record GoalDay(Guid LearningGoalId, IReadOnlyList<Block> Fresh, int Minutes);