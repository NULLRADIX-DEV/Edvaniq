using Edvaniq.SharedKernel;

namespace Edvaniq.Services.Planning.Domain;

// pure functions, the rules are in docs/architecture.md#hinweis-auf-änderungen
public static class PlanChanges
{
    // less than this isn't worth a hint
    public const int LeastMinutes = 20;

    // LearningEngine takes no more in one query
    public const int MostTopics = 20;

    private const int FixedDayCount = 2;

    // the topics LearningEngine has to be asked about, only on the first plan of a study day
    public static IReadOnlyList<Guid> Suspects(PlanInput input, KeptPlan kept, FixedPlan plan)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(kept);
        ArgumentNullException.ThrowIfNull(plan);
        if (!input.SourcesAnswered || !IsNewDay(input, kept))
        {
            return [];
        }

        return
        [
            .. MinutesLater(plan)
                .Where(topic => topic.Value >= LeastMinutes && input.Mastery?.GetValueOrDefault(topic.Key)?.State == TopicState.Weakness)
                .OrderByDescending(topic => topic.Value)
                .ThenBy(topic => topic.Key)
                .Take(MostTopics)
                .Select(topic => topic.Key),
        ];
    }

    // before has the suspects as they were at the last comparison, null without an answer
    public static KeptPlan Apply(PlanInput input, KeptPlan kept, FixedPlan plan, IReadOnlyDictionary<Guid, TopicStanding>? before)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(kept);
        ArgumentNullException.ThrowIfNull(plan);
        var today = StudyDay.Of(input.UtcNow);
        var planned = plan.Kept.Goals.Select(goal => goal.LearningGoalId).ToHashSet();
        var goals = input.Goals.Where(goal => planned.Contains(goal.LearningGoalId)).OrderBy(goal => goal.LearningGoalId).ToList();
        var active = input.Goals.SelectMany(goal => goal.TopicIds).ToHashSet();

        var asked = kept.Basis is null || (IsNewDay(input, kept) && before is not null);
        var basis = new PlanBasis(
            PlanBasis.MinutesOf(input.Budget),
            [.. goals.Select(goal => new GoalExam(goal.LearningGoalId, goal.ExamDay))],
            [.. goals.SelectMany(goal => TopicsOf(goal, input, kept.Basis).Order().Select(topic => new GoalTopic(goal.LearningGoalId, topic)))],
            asked ? input.UtcNow : kept.Basis!.ComparedAt);

        var weaker = before is { Count: > 0 } ? Weaker(input, plan, before) : [];
        var earlier = kept.Change is { } change && change.StudyDay == today ? change : new PlanChange(today, [], []);
        var causes = kept.Basis is { } old ? CausesOf(input, kept, plan, old, goals) : [];
        if (weaker.Count > 0)
        {
            causes.Add(ChangeCause.Mastery);
        }

        // of two budget changes the later one counts
        var budgetAgain = causes.Any(IsBudget);
        var all = earlier with
        {
            Causes = [.. earlier.Causes.Where(cause => !budgetAgain || !IsBudget(cause)).Concat(causes).Distinct().Order()],
            MoreTimeTopicIds = [.. earlier.MoreTimeTopicIds.Concat(weaker).Distinct().Order()],
        };
        return plan.Kept with { Basis = basis, Change = all.WithoutTopics(topic => !active.Contains(topic)) };
    }

    private static List<ChangeCause> CausesOf(PlanInput input, KeptPlan kept, FixedPlan plan, PlanBasis old, List<GoalToPlan> goals)
    {
        var causes = old.Lost.ToHashSet();
        var known = kept.Goals.Select(goal => goal.LearningGoalId).ToHashSet();
        if (known.Count > 0 && (goals.Any(goal => !known.Contains(goal.LearningGoalId)) || known.Any(id => input.Goals.All(goal => goal.LearningGoalId != id))))
        {
            causes.Add(ChangeCause.Goals);
        }

        var exams = old.Exams.ToDictionary(exam => exam.LearningGoalId, exam => exam.ExamDay);
        var topics = old.Topics.ToLookup(topic => topic.LearningGoalId, topic => topic.TopicId);
        foreach (var goal in goals.Where(goal => exams.ContainsKey(goal.LearningGoalId)))
        {
            if (exams[goal.LearningGoalId] != goal.ExamDay)
            {
                // without a date there is no new one to name
                causes.Add(goal.ExamDay is null ? ChangeCause.Goals : ChangeCause.ExamDate);
            }

            // while a new goal fills up its topics come one by one
            if (plan.Settled.Contains(goal.LearningGoalId)
                && !(goal.ExamDay <= StudyDay.Of(input.UtcNow))
                && !topics[goal.LearningGoalId].ToHashSet().SetEquals(TopicsOf(goal, input, old)))
            {
                causes.Add(ChangeCause.Topics);
            }
        }

        if (known.Count > 0 && BudgetCause(old.Minutes, input) is { } budget)
        {
            causes.Add(budget);
        }

        return [.. causes];
    }

    // a lowered budget leaves today and tomorrow alone, that needs its own words
    private static ChangeCause? BudgetCause(IReadOnlyList<int> old, PlanInput input)
    {
        var now = PlanBasis.MinutesOf(input.Budget);
        if (old.SequenceEqual(now))
        {
            return null;
        }

        var today = StudyDay.Of(input.UtcNow);
        int ChangeOn(DateOnly day) => now[(int)day.DayOfWeek] - old[(int)day.DayOfWeek];
        int[] near = [ChangeOn(today), ChangeOn(today.AddDays(1))];
        var anyMore = now.Zip(old).Any(day => day.First > day.Second);
        return !anyMore || (near.Min() < 0 && near.Max() <= 0) ? ChangeCause.BudgetLowered : ChangeCause.Budget;
    }

    // topics with less time than they would have had with their old standing don't count
    private static List<Guid> Weaker(PlanInput input, FixedPlan plan, IReadOnlyDictionary<Guid, TopicStanding> before)
    {
        var fell = before
            .Where(topic => topic.Value.State is TopicState.Building or TopicState.Secure
                && input.Mastery?.GetValueOrDefault(topic.Key)?.State == TopicState.Weakness)
            .ToList();
        if (fell.Count == 0)
        {
            return [];
        }

        var then = new Dictionary<Guid, TopicStanding>(input.Mastery!);
        fell.ForEach(topic => then[topic.Key] = topic.Value);
        var without = MinutesLater(FixedDays.Of(input with { Mastery = then }, plan.Kept));
        var with = MinutesLater(plan);
        return [.. fell.Select(topic => topic.Key).Where(topic => with.GetValueOrDefault(topic) - without.GetValueOrDefault(topic) >= LeastMinutes)];
    }

    // questions that run out are no change of the user's, the topic stays
    private static IEnumerable<Guid> TopicsOf(GoalToPlan goal, PlanInput input, PlanBasis? old)
    {
        var known = old?.Topics.Where(topic => topic.LearningGoalId == goal.LearningGoalId).Select(topic => topic.TopicId).ToHashSet() ?? [];
        return goal.TopicIds.Where(topic => known.Contains(topic) || input.ReadyTopics?.Contains(topic) != false);
    }

    private static Dictionary<Guid, int> MinutesLater(FixedPlan plan) =>
        plan.Week.Days.Skip(FixedDayCount)
            .SelectMany(day => day.Goals.SelectMany(goal => goal.Fresh))
            .GroupBy(block => block.TopicId)
            .ToDictionary(topic => topic.Key, topic => topic.Sum(block => block.Minutes));

    private static bool IsNewDay(PlanInput input, KeptPlan kept) =>
        kept.Basis is { } basis && StudyDay.Of(basis.ComparedAt) < StudyDay.Of(input.UtcNow);

    private static bool IsBudget(ChangeCause cause) => cause is ChangeCause.Budget or ChangeCause.BudgetLowered;
}