namespace Edvaniq.Services.LearningEngine.Domain;

// The one place that turns mastery and recent answers into a topic state. No other service knows these numbers, they
// ask LearningEngine (#367). Constants, not configuration: the state has to come out the same from the same answers
// everywhere, and a changed threshold bumps Mastery.RuleVersion. The carry stands in for the expired records (#365), so
// the state comes out the same as if they were still there.
public static class TopicStates
{
    // Whole percent, like Mastery.Percent shows it (A37: 49 is a weakness, 50 and 79 building, 80 secure).
    public const int WeakBelow = 50;

    public const int SecureFrom = 80;

    // "High error rate lately": at least 2 of the last 3 answers wrong, and only once there are 3. Three because the
    // introduction asks two to three check questions (modes.md), and a short window is what lets a topic with mastery
    // still above 50 turn weak after a run of wrong answers (A39). One slip alone never counts.
    public const int RecentAnswers = 3;

    public const int RecentWrongForWeakness = 2;

    // Mastery and state of one topic from all its learning records. Both come from the same counted records and the
    // same whole percent, so the value shown and the state can't disagree. Before the introduction no answer counts:
    // the topic is new and stands at its start value.
    public static TopicStanding Assess(
        IEnumerable<LearningRecord> records,
        TopicIntroduction? introduction,
        DateTime now,
        double start = Mastery.Start,
        MasteryCarry? carry = null,
        IReadOnlyDictionary<Guid, DateTime>? excludedUntil = null)
    {
        var (introduced, counted) = Counted(Kept(records, excludedUntil), introduction, carry);
        var from = carry?.FoldFor(introduction);
        var corrected = CorrectedStart(records, counted, start, carry, excludedUntil);
        var mastery = Mastery.Percent(Mastery.Of(counted, now, corrected, from));
        return new TopicStanding(mastery, Of(introduced, mastery, counted, from));
    }

    // Secure at the last counted answer, not secure now (docs/spec/glossary.md#wiederholung). Since that answer only the
    // decay has moved the value, so this is "below SecureFrom now, above it without the decay". The same Assess at two
    // points in time, so the rule exists once. Null for any other topic.
    public static DecayedTopic? Decayed(
        IEnumerable<LearningRecord> records,
        TopicIntroduction? introduction,
        DateTime now,
        double start = Mastery.Start,
        MasteryCarry? carry = null,
        IReadOnlyDictionary<Guid, DateTime>? excludedUntil = null)
    {
        var all = records.ToList();
        var (introduced, counted) = Counted(Kept(all, excludedUntil), introduction, carry);
        DateTime? last = counted.Count > 0 ? counted.Max(record => record.AnsweredAt) : carry?.FoldFor(introduction)?.At;
        if (!introduced || last is not { } lastAnsweredAt)
        {
            return null;
        }

        var then = Assess(all, introduction, lastAnsweredAt, start, carry, excludedUntil);
        var current = Assess(all, introduction, now, start, carry, excludedUntil);
        return then.State == TopicState.Secure && current.State != TopicState.Secure
            ? new DecayedTopic(current.Mastery, then.Mastery, lastAnsweredAt)
            : null;
    }

    // Up to and including, a card starts over right after its last old answer
    private static bool IsExcluded(LearningRecord record, IReadOnlyDictionary<Guid, DateTime>? excludedUntil) =>
        excludedUntil?.TryGetValue(record.ItemId, out var until) == true && record.AnsweredAt <= until;

    // Excluded answers and short tests count for nothing here, except for what the carry holds
    internal static List<LearningRecord> Kept(IEnumerable<LearningRecord> records, IReadOnlyDictionary<Guid, DateTime>? excludedUntil) =>
        [.. records.Where(record => record.Source != Mode.Placement && !IsExcluded(record, excludedUntil))];

    internal static List<LearningRecord> Placements(IEnumerable<LearningRecord> records, IReadOnlyDictionary<Guid, DateTime>? excludedUntil) =>
        [.. records.Where(record => record.Source == Mode.Placement && !IsExcluded(record, excludedUntil))];

    // Only short test answers before the first counted one, later ones would rewrite old results
    internal static double CorrectedStart(
        IEnumerable<LearningRecord> records,
        List<LearningRecord> counted,
        double start,
        MasteryCarry? carry,
        IReadOnlyDictionary<Guid, DateTime>? excludedUntil)
    {
        var first = counted.Count > 0 ? counted.Min(record => record.AnsweredAt) : DateTime.MaxValue;
        var inTime = Placements(records, excludedUntil).Where(record => record.AnsweredAt < first).ToList();
        var right = inTime.Count(record => record.Correct);
        return StartValue.Corrected(start, (carry?.PlacementRight ?? 0) + right, (carry?.PlacementWrong ?? 0) + inTime.Count - right);
    }

    // A carry without a value only held uncounted records, it introduces no more than they did
    internal static (bool Introduced, List<LearningRecord> Counted) Counted(
        List<LearningRecord> records, TopicIntroduction? introduction, MasteryCarry? carry) =>
        introduction is not null ? (true, records.Where(introduction.Counts).ToList())
        : carry?.Value is not null ? (true, records)
        : IntroducedByFirstQuestion(records);

    // Without an introduction the first question stands in, cards alone never do
    public static (bool Introduced, List<LearningRecord> Counted) IntroducedByFirstQuestion(List<LearningRecord> records)
    {
        var counted = records
            .OrderBy(record => record.AnsweredAt)
            .ThenBy(record => record.AnswerId)
            .SkipWhile(record => record.IsCard)
            .ToList();
        return (counted.Count > 0, counted);
    }

    public static TopicState Of(bool introduced, int mastery, IEnumerable<LearningRecord> records, MasteryFold? from = null)
    {
        if (!introduced)
        {
            return TopicState.New;
        }

        if (mastery < WeakBelow || HasHighRecentErrorRate(records, from))
        {
            return TopicState.Weakness;
        }

        return mastery >= SecureFrom ? TopicState.Secure : TopicState.Building;
    }

    // Questions only, or a single "Nochmal" would weigh as much here as a wrong quiz answer
    public static bool HasHighRecentErrorRate(IEnumerable<LearningRecord> records, MasteryFold? from = null)
    {
        var recent = records
            .Where(record => !record.IsCard)
            .OrderByDescending(record => record.AnsweredAt)
            .ThenByDescending(record => record.AnswerId)
            .Take(RecentAnswers)
            .Select(record => record.Correct)
            .ToList();
        if (from is not null)
        {
            recent.AddRange(new bool?[] { from.LastCorrect, from.PreviousCorrect, from.EarlierCorrect }.OfType<bool>());
        }

        recent = [.. recent.Take(RecentAnswers)];
        return recent.Count == RecentAnswers && recent.Count(correct => !correct) >= RecentWrongForWeakness;
    }
}