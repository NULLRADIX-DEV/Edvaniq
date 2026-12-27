namespace Edvaniq.Services.Planning.Domain;

// pure function, the rules are in docs/architecture.md#lernplan-eines-lernziels
public static class StudyPlanner
{
    public const int BlockMinutes = TimeNeeds.NewTopicMinutes;

    // Less learn time than one full block per topic means the time is too short, see #370.
    public const int MinLearnMinutesPerTopic = BlockMinutes;

    public const int Step = 5;

    public const int ReviewShareInPercent = 20;

    public const int MaxReviewMinutes = 10;

    public const int FinalPhaseShareInPercent = 20;

    public const int MinFinalPhaseDays = 2;

    // a new topic comes to its first review sooner, but never pushes the others out for good
    public const int FirstReviewHeadStartDays = 4;

    // A learning goal without an exam is planned for this many study days from today, see #371.
    public const int RollingDays = 7;

    // an exam further away than this is planned like none, nobody needs a plan for ten years
    public const int MaxPlannedDays = 365;

    // examDay null: no exam, so a rolling plan over RollingDays.
    public static StudyPlan Plan(IReadOnlyCollection<TopicToPlan> topics, DailyBudget budget, DateOnly today, DateOnly? examDay)
    {
        ArgumentNullException.ThrowIfNull(budget);
        return Plan(topics, budget.MinutesOn, today, examDay);
    }

    // days without minutes are left out, fixedDays are the first ones and stay as they are
    public static StudyPlan Plan(
        IReadOnlyCollection<TopicToPlan> topics, Func<DateOnly, int> minutesOn, DateOnly today, DateOnly? examDay, IReadOnlyList<FixedDay>? fixedDays = null)
    {
        ArgumentNullException.ThrowIfNull(topics);
        ArgumentNullException.ThrowIfNull(minutesOn);
        Validate(topics);
        var ahead = FixedStart.Of(topics, fixedDays ?? [], today);

        // a strength at 100 % has nothing left to learn but still gets reviews
        var weighted = ahead.Topics
            .Where(topic => topic.Weight > 0 || (topic.IsSecure && topic.Size > 0))
            .Select(topic => new Weighted(topic.TopicId, topic.Weight, topic.IsNew, topic.IsWeakness, topic.IsFoundation, topic.Rank, topic.Mastery, topic.IntroducedToday, topic.IsSecure, topic.Past, topic.HasTodaysReview, ahead.Introduced.Contains(topic.TopicId)))
            .OrderByDescending(topic => topic.Weight)
            .ThenBy(topic => topic.Rank)
            .ThenBy(topic => topic.TopicId)
            .ToList();

        if (examDay > today.AddDays(MaxPlannedDays))
        {
            examDay = null;
        }

        var lastDay = examDay ?? today.AddDays(RollingDays);
        var days = new List<DateOnly>();
        var dayMinutes = new List<int>();
        for (var day = ahead.Start; day < lastDay; day = day.AddDays(1))
        {
            if (minutesOn(day) is > 0 and var minutes)
            {
                days.Add(day);
                dayMinutes.Add(minutes);
            }
        }

        if (weighted.All(topic => topic.Weight == 0))
        {
            return StudyPlan.Empty;
        }

        if (days.Count == 0)
        {
            var repeats = weighted.Any(topic => topic is { Weight: > 0, IsNew: false, IsAhead: false, IntroducedToday: false });
            var tooMany = Shorten(weighted, ahead.LearnMinutes, newCanLearn: !repeats).Contains(true);
            var learning = ahead.Days.SelectMany(day => day.Blocks).Where(block => block.Kind == BlockKind.Learn).Select(block => block.TopicId).ToHashSet();
            return new StudyPlan(ahead.Days)
            {
                Overbooked = OverbookedOf(weighted, ahead.Days, lastDay, ahead.LearnMinutes, repeats, today, examDay),

                // the fixed blocks have decided already, not the weights
                Shortened = !tooMany
                    ? []
                    : [.. weighted.Where(topic => topic.Weight > 0 && !(repeats && topic.IsNew) && !learning.Contains(topic.TopicId)).Select(topic => topic.TopicId).Order()],
            };
        }

        var fixedStudyDays = (fixedDays ?? []).Count(day => day.Blocks.Any() || minutesOn(day.StudyDay) > 0);
        var finalPhase = examDay is null ? 0 : Math.Min(days.Count, FinalPhaseDays(fixedStudyDays + days.Count));
        // a topic introduced today doesn't change the rest of the day
        bool Introduced(Weighted topic) => !topic.IsNew && !(topic.IntroducedToday && days[0] == today);
        var anyIntroduced = weighted.Any(Introduced);

        // Day 0 has learn time whenever it has no review, so from day 1 on something is introduced.
        var hasReview = days.Select((_, i) => anyIntroduced || i > 0).ToList();
        var learnMinutes = dayMinutes.Select((minutes, i) => minutes - (hasReview[i] ? ReviewMinutes(minutes) : 0)).ToList();

        var nothingToRepeat = !weighted.Any(topic => topic.Weight > 0 && Introduced(topic));
        var withoutFinalPhase = finalPhase > 0 && nothingToRepeat && learnMinutes.Take(days.Count - finalPhase).Sum(minutes => (long)minutes) == 0;
        if (withoutFinalPhase)
        {
            // with nothing else to learn, new topics right before the exam beat an empty plan
            finalPhase = 0;
        }

        // without a review to take them, the minutes beside the steps go to the first topic
        var leftOnDayZero = hasReview[0] ? 0 : learnMinutes[0] % Step;
        learnMinutes[0] -= leftOnDayZero;

        var firstFinal = days.Count - finalPhase;
        var beforeMinutes = learnMinutes.Take(firstFinal).Sum(minutes => (long)minutes);
        var allLearnMinutes = learnMinutes.Sum(minutes => (long)minutes) + leftOnDayZero + ahead.LearnMinutes;
        var shortened = Shorten(
            weighted,
            allLearnMinutes,
            newCanLearn: beforeMinutes > 0 || leftOnDayZero > 0);
        var learnWeights = weighted.Select((topic, i) => shortened[i] ? 0 : topic.Weight).ToList();
        var first = InMaterialOrder(weighted).First(i => learnWeights[i] > 0);

        // the fixed days are part of the final phase once nothing comes before it
        var fixedMinutes = weighted.Select((topic, i) => learnWeights[i] == 0 ? 0 : ahead.OpenMinutes(topic.TopicId)).ToArray();
        var before = ShareRest(beforeMinutes, learnWeights, firstFinal > 0 ? fixedMinutes : new long[weighted.Count]);
        KeepSmallNewTopics(before, weighted, learnWeights);
        var inFinal = weighted.Select((topic, i) => !topic.IsNew || before[i] > 0 || (i == first && leftOnDayZero > 0)).ToList();
        var final = ShareRest(
            learnMinutes.Skip(firstFinal).Sum(minutes => (long)minutes),
            learnWeights.Select((weight, i) => inFinal[i] ? weight : 0).ToList(),
            firstFinal > 0 ? new long[weighted.Count] : fixedMinutes);

        // the priority rule picks for today and tomorrow, later days go by share
        var pickDay = ahead.Start <= today.AddDays(1) ? ahead.Start : (DateOnly?)null;
        var plan = Fill(today, pickDay, days, dayMinutes, weighted, hasReview, learnMinutes, leftOnDayZero, first, firstFinal, before, final);

        // once today's topics are introduced, tomorrow is a final phase after all
        var noNewFrom = withoutFinalPhase ? days[0].AddDays(1) : firstFinal < days.Count ? days[firstFinal] : lastDay;
        var anythingToRepeat = weighted.Any(topic => topic.Weight > 0 && Introduced(topic) && !topic.IsAhead);
        var all = plan with { Days = [.. ahead.Days, .. plan.Days] };
        return all with
        {
            Overbooked = OverbookedOf(weighted, all.Days, noNewFrom, allLearnMinutes, anythingToRepeat, today, examDay),
            Shortened = [.. weighted.Where((topic, i) => shortened[i] && ahead.OpenMinutes(topic.TopicId) == 0).Select(topic => topic.TopicId).Order()],
        };
    }

    // #514: does every new topic and weakness get its time before the exam
    private static Overbooked? OverbookedOf(
        List<Weighted> topics, IReadOnlyList<DayPlan> plan, DateOnly noNewFrom, long learnMinutes, bool anythingToRepeat, DateOnly today, DateOnly? examDay)
    {
        var needed = topics.Where(topic => topic.Weight > 0 && (topic.IsNew || topic.IsAhead || topic.IsWeakness)).ToList();
        if (examDay is not { } exam || needed.Count == 0)
        {
            return null;
        }

        var firstLearned = plan
            .SelectMany(day => day.Blocks.Where(block => block.Kind == BlockKind.Learn).Select(block => (block.TopicId, day.StudyDay)))
            .GroupBy(entry => entry.TopicId)
            .ToDictionary(topic => topic.Key, topic => topic.Min(entry => entry.StudyDay));
        var without = needed.Where(topic => !firstLearned.TryGetValue(topic.TopicId, out var day) || (topic.IsNew && day >= noNewFrom)).ToList();
        if (without.Count == 0 && learnMinutes >= (long)MinLearnMinutesPerTopic * needed.Count)
        {
            return null;
        }

        // by the calendar, days without minutes only need a bigger budget
        var daysLeft = exam.DayNumber - today.DayNumber;
        var tooClose = anythingToRepeat && FinalPhaseDays(daysLeft) == daysLeft && without.Any(topic => topic.IsNew);
        return new Overbooked(tooClose ? OverbookedCause.ExamTooClose : OverbookedCause.Budget, [.. without.Select(topic => topic.TopicId).Order()]);
    }

    // #370: too short for a block each, the order of who stays is in docs/architecture.md
    private static bool[] Shorten(List<Weighted> topics, long learnMinutes, bool newCanLearn)
    {
        var shortened = new bool[topics.Count];
        var candidates = Enumerable.Range(0, topics.Count).Where(i => topics[i].Weight > 0 && (newCanLearn || !topics[i].IsNew)).ToList();
        var room = Math.Max(1, learnMinutes / MinLearnMinutesPerTopic);
        if (candidates.Count <= room)
        {
            return shortened;
        }

        // a new topic would never be seen, an introduced one still has its reviews
        var kept = (long)candidates.Count(i => topics[i].IsWeakness);
        var others = candidates.Where(i => !topics[i].IsWeakness).OrderBy(i => topics[i].IsFoundation ? 0 : topics[i].IsNew ? 1 : 2).ThenBy(i => i);
        foreach (var i in others)
        {
            if (kept < room)
            {
                kept++;
            }
            else
            {
                shortened[i] = true;
            }
        }

        return shortened;
    }

    // The last rounded 20 % of the study days, at least 2, and never more days than there are. 10 days give 2, 13 give 3.
    public static int FinalPhaseDays(int studyDays) =>
        Math.Min(studyDays, Math.Max(MinFinalPhaseDays, (int)Math.Round(studyDays * FinalPhaseShareInPercent / 100.0, MidpointRounding.AwayFromZero)));

    // 20 % of the day's minutes in steps of 5, at least 5 and at most 10, plus the minutes of the day that don't fill a
    // step, so every learn block can stay a multiple of 5. A budget below 5 minutes is all review.
    public static int ReviewMinutes(int dayMinutes)
    {
        var rest = dayMinutes % Step;
        var share = (dayMinutes - rest) * ReviewShareInPercent / 100 / Step * Step;
        return Math.Min(dayMinutes, Math.Clamp(share, Step, MaxReviewMinutes) + rest);
    }

    private static void Validate(IReadOnlyCollection<TopicToPlan> topics)
    {
        var ids = new HashSet<Guid>();
        foreach (var topic in topics)
        {
            ArgumentNullException.ThrowIfNull(topic, nameof(topics));
            ArgumentOutOfRangeException.ThrowIfNegative(topic.Size, nameof(topics));
            ArgumentOutOfRangeException.ThrowIfNegative(topic.Mastery, nameof(topics));
            ArgumentOutOfRangeException.ThrowIfGreaterThan(topic.Mastery, 100, nameof(topics));
            if (!ids.Add(topic.TopicId))
            {
                throw new ArgumentException($"Topic {topic.TopicId} is in the list twice.", nameof(topics));
            }
        }
    }

    // Weights come sorted, heaviest first. A weight of 0 gets nothing.
    private static long[] Share(long total, List<long> weights)
    {
        var quotas = new long[weights.Count];
        var sum = weights.Aggregate(Int128.Zero, (acc, weight) => acc + weight);
        if (sum == 0)
        {
            return quotas;
        }

        var steps = total / Step;
        var remainders = new Int128[weights.Count];
        for (var i = 0; i < weights.Count; i++)
        {
            var exact = (Int128)steps * weights[i];
            quotas[i] = (long)(exact / sum);
            remainders[i] = exact % sum;
        }

        var left = steps - quotas.Sum();
        var byRemainder = Enumerable.Range(0, weights.Count)
            .Where(i => weights[i] > 0)
            .OrderByDescending(i => remainders[i])
            .ThenBy(i => i);
        foreach (var i in byRemainder.Take((int)left))
        {
            quotas[i]++;
        }

        for (var i = 0; i < quotas.Length; i++)
        {
            quotas[i] *= Step;
        }

        quotas[weights.FindIndex(weight => weight > 0)] += total % Step;
        return quotas;
    }

    // what is left of each share after the fixed days, together exactly total
    private static long[] ShareRest(long total, List<long> weights, long[] fixedMinutes)
    {
        var quotas = Share(total + fixedMinutes.Where((_, i) => weights[i] > 0).Sum(), weights);
        for (var i = 0; i < quotas.Length; i++)
        {
            quotas[i] = Math.Max(0, quotas[i] - fixedMinutes[i]);
        }

        // a topic with more than its share there takes it from the largest ones
        for (var over = quotas.Sum() - total; over > 0;)
        {
            var largest = Array.LastIndexOf(quotas, quotas.Max());
            var step = Math.Min(over, Math.Min(Step, quotas[largest]));
            quotas[largest] -= step;
            over -= step;
        }

        return quotas;
    }

    // a new topic whose share rounds to nothing gets one step from the largest share
    private static void KeepSmallNewTopics(long[] quotas, List<Weighted> topics, List<long> weights)
    {
        for (var i = 0; i < quotas.Length; i++)
        {
            if (!topics[i].IsNew || weights[i] == 0 || quotas[i] > 0)
            {
                continue;
            }

            var giver = Enumerable.Range(0, quotas.Length)
                .Where(other => quotas[other] >= (topics[other].IsNew || topics[other].IsWeakness ? 2 * Step : Step))
                .OrderByDescending(other => quotas[other])
                .ThenByDescending(other => other)
                .Cast<int?>()
                .FirstOrDefault();
            if (giver is null)
            {
                return;
            }

            quotas[giver.Value] -= Step;
            quotas[i] = Step;
        }
    }

    private static StudyPlan Fill(
        DateOnly today,
        DateOnly? pickDay,
        List<DateOnly> days,
        List<int> dayMinutes,
        List<Weighted> topics,
        List<bool> hasReview,
        List<int> learnMinutes,
        int leftOnDayZero,
        int first,
        int firstFinal,
        long[] before,
        long[] final)
    {
        var introduced = topics.Select(topic => !topic.IsNew).ToArray();
        var pasts = topics.Select(topic => topic.Past).ToArray();
        var open = before.ToArray();
        var plan = new List<DayPlan>();
        IReadOnlyList<Block> candidates = [];
        for (var d = 0; d < days.Count; d++)
        {
            var quotas = d < firstFinal ? before : final;
            if (d == firstFinal)
            {
                open = final.ToArray();
            }

            var blocks = new List<Block>();
            if (hasReview[d])
            {
                var next = days[d] == today ? topics.FindIndex(topic => topic.HasTodaysReview && !topic.IsNew) : -1;
                if (next < 0)
                {
                    // in the final phase a strength without learn time waits like the others
                    next = NextReview(introduced, pasts, days[d], i => topics[i].IsSecure && (d < firstFinal || final[i] > 0));
                }

                pasts[next] = pasts[next] with { LastReview = days[d] };
                blocks.Add(new Block(topics[next].TopicId, dayMinutes[d] - learnMinutes[d], BlockKind.Review));
            }

            var learned = new List<int>();
            if (days[d] == pickDay)
            {
                candidates = [.. blocks, .. LearnCandidates(topics, open, quotas, learnMinutes[0], leftOnDayZero, first)];
                blocks = PickDay(topics, candidates, dayMinutes[0], days[d]);
                var loose = leftOnDayZero;
                foreach (var block in blocks.Where(block => block.Kind == BlockKind.Learn))
                {
                    var i = topics.FindIndex(topic => topic.TopicId == block.TopicId);
                    var beside = Math.Min(loose, block.Minutes % Step);
                    loose -= beside;
                    open[i] = Math.Max(0, open[i] - (block.Minutes - beside));
                    Introduce(i, days[d]);
                }

                if (blocks.Count > 0)
                {
                    plan.Add(new DayPlan(days[d], blocks));
                }

                continue;
            }

            var dayLeft = (long)learnMinutes[d];
            while (dayLeft > 0)
            {
                var next = MostOpen(open, quotas);
                if (next < 0)
                {
                    break;
                }

                var minutes = Math.Min(BlockMinutes, Math.Min(open[next], dayLeft));
                blocks.Add(new Block(topics[next].TopicId, (int)minutes));
                learned.Add(next);
                open[next] -= minutes;
                dayLeft -= minutes;
            }

            if (d == 0 && leftOnDayZero > 0)
            {
                blocks.Add(new Block(topics[first].TopicId, leftOnDayZero));
                learned.Add(first);
            }

            // Introduced once its first learn block is done, so it can come up for review from the next day on.
            learned.ForEach(i => Introduce(i, days[d]));

            if (blocks.Count > 0)
            {
                plan.Add(new DayPlan(days[d], blocks));
            }
        }

        return new StudyPlan(plan) { Candidates = candidates };

        void Introduce(int i, DateOnly day)
        {
            if (!introduced[i])
            {
                introduced[i] = true;
                pasts[i] = pasts[i] with { FirstLearned = day };
            }
        }
    }

    // a block for every topic with open time, then more by weight until the day could be full
    private static List<Block> LearnCandidates(List<Weighted> topics, long[] open, long[] quotas, int minutes, int loose, int first)
    {
        var rest = open.ToArray();
        var parts = topics.Select(_ => new List<int>()).ToList();
        var sum = 0L;
        void Add(int i, long most)
        {
            var part = (int)Math.Min(BlockMinutes, Math.Min(rest[i], most));
            parts[i].Add(part);
            rest[i] -= part;
            sum += part;
        }

        if (minutes > 0)
        {
            for (var i = 0; i < topics.Count; i++)
            {
                // a weakness whose share rounds to nothing would leave its place to a new topic
                if (rest[i] == 0 && topics[i].IsWeakness && !topics[i].IsNew)
                {
                    rest[i] = Step;
                }

                if (rest[i] > 0)
                {
                    Add(i, BlockMinutes);
                }
            }

            while (sum < minutes && MostOpen(rest, quotas) is >= 0 and var next)
            {
                Add(next, minutes - sum);
            }
        }

        if (loose > 0)
        {
            AddLoose(parts[first], loose);
        }

        return [.. InMaterialOrder(topics).SelectMany(i => parts[i].Select(part => new Block(topics[i].TopicId, part)))];
    }

    // into the first block, a full one gives a step back: 15 and 2 become 12 and 5
    private static void AddLoose(List<int> parts, int loose)
    {
        if (parts.Count == 0)
        {
            parts.Add(loose);
            return;
        }

        parts[0] += loose;
        if (parts[0] > BlockMinutes)
        {
            parts[0] -= Step;
            parts.Insert(1, Step);
        }
    }

    private static List<Block> PickDay(List<Weighted> topics, IReadOnlyList<Block> candidates, int minutes, DateOnly day)
    {
        var standings = topics.ToDictionary(
            topic => topic.TopicId,
            topic => new TopicStanding(topic.Mastery, topic.IsNew ? TopicState.New : topic.IsWeakness ? TopicState.Weakness : TopicState.Building));
        return [.. TodayPick.Of([new GoalCandidates(new GoalDay(Guid.Empty, candidates, minutes), ExamDay: null)], standings, minutes, day).Select(entry => entry.Block)];
    }

    private static IEnumerable<int> InMaterialOrder(List<Weighted> topics) =>
        Enumerable.Range(0, topics.Count).OrderBy(i => topics[i].Rank).ThenBy(i => topics[i].TopicId);

    // the longest wait first, a strength loses a tie, then the heavier topic
    private static int NextReview(bool[] introduced, TopicPast[] pasts, DateOnly day, Func<int, bool> isStrength) =>
        Enumerable.Range(0, introduced.Length)
            .Where(i => introduced[i])
            .OrderByDescending(i => Waited(pasts[i], day, isStrength(i)))
            .ThenBy(i => isStrength(i) ? 1 : 0)
            .ThenBy(i => i)
            .First();

    // a topic without any session comes first, nobody knows how long it waited
    private static int Waited(TopicPast past, DateOnly day, bool isStrength) => past switch
    {
        { LastReview: { } last } => (day.DayNumber - last.DayNumber) * (isStrength ? 1 : 2),
        // introduced today, the review of today was on another topic already
        { FirstLearned: { } first } when first == day => 0,
        { FirstLearned: { } first } => day.DayNumber - first.DayNumber + FirstReviewHeadStartDays,
        _ => int.MaxValue,
    };

    // The topic with the largest open share open/quota, the earlier one on a tie. -1 when nothing is open.
    private static int MostOpen(long[] open, long[] quotas)
    {
        var best = -1;
        for (var i = 0; i < open.Length; i++)
        {
            if (open[i] == 0)
            {
                continue;
            }

            if (best < 0 || (Int128)open[i] * quotas[best] > (Int128)open[best] * quotas[i])
            {
                best = i;
            }
        }

        return best;
    }

    private sealed record Weighted(Guid TopicId, long Weight, bool IsNew, bool IsWeakness, bool IsFoundation, int Rank, int Mastery, bool IntroducedToday, bool IsSecure, TopicPast Past, bool HasTodaysReview, bool IsAhead);
}