using Edvaniq.SharedKernel;

namespace Edvaniq.Services.Planning.Domain;

// pure function, the rules are in docs/architecture.md#heute-und-morgen-bleiben-stehen
public static class FixedDays
{
    public static FixedPlan Of(PlanInput input, KeptPlan kept)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(kept);
        return new Run(input, kept).Plan();
    }

    private sealed class Run(PlanInput input, KeptPlan kept)
    {
        private readonly DateOnly today = StudyDay.Of(input.UtcNow);

        private readonly IReadOnlyDictionary<Guid, TopicStanding> mastery = Introduced(
            input.Mastery ?? new Dictionary<Guid, TopicStanding>(),
            input.Mastery is null ? [] : LearnedBefore(input.Goals, StudyDay.Of(input.UtcNow)));

        private readonly Dictionary<Guid, GoalToPlan> goals = input.Goals.ToDictionary(goal => goal.LearningGoalId);

        private readonly Dictionary<Guid, KeptGoal> known = kept.Goals.ToDictionary(goal => goal.LearningGoalId);

        public FixedPlan Plan()
        {
            var tomorrow = today.AddDays(1);
            var working = input.Goals
                .Where(goal => TodayPlanner.HasWork(goal, mastery, today, input.ReadyTopics))
                .Select(goal => goal.LearningGoalId)
                .ToHashSet();
            var replan = input.SourcesAnswered && (kept.Past.Any(day => IsMissed(day, working)) || working.Any(goal => !known.ContainsKey(goal) || IsLeftOut(goals[goal])));
            var loose = working.Any(goal => !IsSettled(goal));

            var first = DayOf(today, input.Goals, mastery, replan, loose);
            var after = AfterToday(first.Blocks);
            var second = DayOf(tomorrow, WithFixed((today, first.Blocks)), after, replan, loose);
            var week = GoalsPlanner.Week(
                WithFixed((today, first.Blocks), (tomorrow, second.Blocks)), mastery, input.Budget, input.UtcNow, input.ReadyTopics);

            var next = new KeptPlan(
                kept.Version,
                [
                    .. input.Goals
                        .Where(goal => known.ContainsKey(goal.LearningGoalId) || working.Contains(goal.LearningGoalId))
                        .Select(goal => KeptOf(goal, replan))
                        .OrderBy(goal => goal.LearningGoalId),
                ],
                [KeptOf(today, first, mastery), KeptOf(tomorrow, second, after)]);
            return new FixedPlan(week, first.Blocks, second.Blocks, next);
        }

        private Day DayOf(
            DateOnly day, IReadOnlyCollection<GoalToPlan> planned, IReadOnlyDictionary<Guid, TopicStanding> standings, bool replan, bool loose)
        {
            var isToday = day == today;
            var before = kept.Days.FirstOrDefault(entry => entry.StudyDay == day);
            List<DayBlock> held = replan
                ? []
                : [.. Usable(day, standings).Where(block => !input.SourcesAnswered || IsSettled(block.LearningGoalId)).Select(block => new DayBlock(block.Id, block.LearningGoalId, block.Block, Done: false))];
            IReadOnlyList<DoneBlock> done = isToday ? input.Done : [];
            IReadOnlyList<StartedBlock> started = isToday ? input.Started : [];
            var budget = input.Budget.MinutesOn(day);
            var blocks = DayBlocks.Today(input.OwnerId, day, [], standings, done, started, budget, held);
            var room = budget - blocks.Sum(block => block.Block.Minutes);

            // minutes the planner couldn't fill before don't count, a finished day would open again
            if (replan || before is null || blocks.Count == 0 || (input.SourcesAnswered && (loose || room > before.FreeMinutes)))
            {
                var week = GoalsPlanner.Week(planned, mastery, input.Budget, input.UtcNow, input.ReadyTopics);
                blocks = DayBlocks.Today(input.OwnerId, day, week.Candidates, standings, done, started, budget, held);
            }

            return new Day(blocks, held.Select(block => block.Id).ToHashSet());
        }

        // the kept blocks that can still be learned that day
        private IEnumerable<KeptBlock> Usable(DateOnly day, IReadOnlyDictionary<Guid, TopicStanding> standings) =>
            (kept.Days.FirstOrDefault(entry => entry.StudyDay == day)?.Blocks ?? []).Where(block =>
                goals.TryGetValue(block.LearningGoalId, out var goal)
                && !(goal.ExamDay <= day)
                && goal.TopicIds.Contains(block.Block.TopicId)
                && input.ReadyTopics?.Contains(block.Block.TopicId) != false
                && !IsReviewOfANewTopic(block, standings));

        // its first learn block was missed, there is nothing to review yet
        private bool IsReviewOfANewTopic(KeptBlock block, IReadOnlyDictionary<Guid, TopicStanding> standings) =>
            block.Block.Kind == BlockKind.Review && IsNeverLearned(block.Block.TopicId, standings);

        private bool IsNeverLearned(Guid topic, IReadOnlyDictionary<Guid, TopicStanding> standings) =>
            input.SourcesAnswered && TodayPlanner.IsNew(topic, standings) && input.Done.All(done => done.TopicId != topic);

        // the day a goal came into the plan never counts
        private bool IsMissed(PastDay day, HashSet<Guid> working) =>
            !day.Learned && day.LearningGoalIds.Any(goal => working.Contains(goal) && known.TryGetValue(goal, out var entry) && entry.Since < day.StudyDay);

        // until then its topics may still come in one by one
        private bool IsSettled(Guid goal) =>
            (known.TryGetValue(goal, out var entry) && entry.Since < today)
            || input.GoalsWithSession.Contains(goal)
            || input.Done.Any(block => block.LearningGoalId == goal);

        // its exam is so close that it would never get a block after the fixed days
        private bool IsLeftOut(GoalToPlan goal) =>
            goal.ExamDay is { } exam
            && IsClose(exam)
            && known[goal.LearningGoalId].ReplannedFor != exam
            && input.Done.All(block => block.LearningGoalId != goal.LearningGoalId)
            && input.Started.All(block => block.LearningGoalId != goal.LearningGoalId)
            && Usable(today, mastery).Concat(Usable(today.AddDays(1), mastery)).All(block => block.LearningGoalId != goal.LearningGoalId);

        private bool IsClose(DateOnly exam) => exam > today && exam <= today.AddDays(2);

        // a topic learned today is no new one tomorrow
        private Dictionary<Guid, TopicStanding> AfterToday(IReadOnlyList<DayBlock> blocks) =>
            Introduced(mastery, blocks.Where(block => block.Block.Kind == BlockKind.Learn).Select(block => block.Block.TopicId));

        // LearningEngine hears of a session a moment later, right after 04:00 the topic can still look new
        private static IEnumerable<Guid> LearnedBefore(IReadOnlyList<GoalToPlan> goals, DateOnly day) =>
            goals.SelectMany(goal => goal.TopicIds.Where(topic => goal.Pasts?.GetValueOrDefault(topic)?.FirstLearned < day));

        private static Dictionary<Guid, TopicStanding> Introduced(IReadOnlyDictionary<Guid, TopicStanding> standings, IEnumerable<Guid> learned)
        {
            var after = new Dictionary<Guid, TopicStanding>(standings);
            foreach (var topic in learned)
            {
                if (TodayPlanner.IsNew(topic, after))
                {
                    after[topic] = new TopicStanding(
                        after.TryGetValue(topic, out var standing) ? standing.Mastery : TodayPlanner.MasteryOfATopicLearningEngineDoesNotKnow, TopicState.Building);
                }
            }

            return after;
        }

        private List<GoalToPlan> WithFixed(params (DateOnly StudyDay, IReadOnlyList<DayBlock> Blocks)[] days) =>
            [.. input.Goals.Select(goal => goal with
            {
                Fixed = [.. days.Select(day => new FixedDay(day.StudyDay, BlocksOf(goal, day.Blocks, done: true), BlocksOf(goal, day.Blocks, done: false)))],
            })];

        private static List<Block> BlocksOf(GoalToPlan goal, IReadOnlyList<DayBlock> blocks, bool done) =>
            [.. blocks.Where(block => block.LearningGoalId == goal.LearningGoalId && block.Done == done).Select(block => block.Block)];

        private KeptGoal KeptOf(GoalToPlan goal, bool replan)
        {
            var entry = known.GetValueOrDefault(goal.LearningGoalId) ?? new KeptGoal(goal.LearningGoalId, today);
            return replan && goal.ExamDay is { } exam && IsClose(exam) ? entry with { ReplannedFor = exam } : entry;
        }

        // blocks that stayed keep their place and reason, a topic missed on its first day is new again
        private KeptDay KeptOf(DateOnly day, Day planned, IReadOnlyDictionary<Guid, TopicStanding> standings)
        {
            var before = kept.Days.FirstOrDefault(entry => entry.StudyDay == day)?.Blocks ?? [];
            var begun = day == today ? input.Done.Select(block => block.Id).Concat(input.Started.Select(block => block.Id)).ToHashSet() : [];
            var byId = planned.Blocks.ToDictionary(block => block.Id);
            List<KeptBlock> stayed = [.. before.Where(block => byId.ContainsKey(block.Id) && (planned.Held.Contains(block.Id) || begun.Contains(block.Id)))];
            var stayedIds = stayed.Select(block => block.Id).ToHashSet();
            return new KeptDay(
                day,
                Math.Max(0, input.Budget.MinutesOn(day) - planned.Blocks.Sum(block => block.Block.Minutes)),
                [
                    .. stayed.Select(block => block with
                    {
                        Block = byId[block.Id].Block,
                        Reason = block.Block.Kind == BlockKind.Learn && IsNeverLearned(block.Block.TopicId, standings) ? BlockReasonKind.New : block.Reason,
                    }),
                    .. planned.Blocks.Where(block => !stayedIds.Contains(block.Id)).Select(block => new KeptBlock(
                        block.Id,
                        block.LearningGoalId,
                        block.Block,
                        BlockReasons.Of(block, input.Mastery is null ? null : standings, goals.GetValueOrDefault(block.LearningGoalId)?.ExamDay, day)?.Kind)),
                ]);
        }
    }

    private sealed record Day(IReadOnlyList<DayBlock> Blocks, IReadOnlySet<Guid> Held);
}

// null from a service that is down, without SourcesAnswered nothing kept may change
public sealed record PlanInput(
    string OwnerId,
    DateTime UtcNow,
    IReadOnlyList<GoalToPlan> Goals,
    IReadOnlyDictionary<Guid, TopicStanding>? Mastery,
    IReadOnlySet<Guid>? ReadyTopics,
    DailyBudget Budget,
    IReadOnlyList<DoneBlock> Done,
    IReadOnlyList<StartedBlock> Started,
    IReadOnlySet<Guid> GoalsWithSession,
    bool SourcesAnswered);

// Week has the days after tomorrow, Kept is what to store
public sealed record FixedPlan(GoalsWeek Week, IReadOnlyList<DayBlock> Today, IReadOnlyList<DayBlock> Tomorrow, KeptPlan Kept);