using Edvaniq.BuildingBlocks.Domain;

namespace Edvaniq.Services.LearningEngine.Domain;

// What expired learning records of a topic leave behind, its mastery goes on as if they were there
public sealed class MasteryCarry : IOwnedByUser
{
    private MasteryCarry(string ownerId, Guid topicId)
    {
        OwnerId = ownerId;
        TopicId = topicId;
    }

    public string OwnerId { get; private set; }

    public Guid TopicId { get; private set; }

    // Null while no expired record counted, all came before the introduction or were flagged
    public double? Value { get; private set; }

    // UTC, the time of the last counted record that went.
    public DateTime? At { get; private set; }

    // Questions only, null while just cards went
    public bool? LastCorrect { get; private set; }

    public bool? PreviousCorrect { get; private set; }

    // Null in carries from before #444
    public bool? EarlierCorrect { get; private set; }

    // Expired short test answers, still needed for the start until a counted answer expires
    public int PlacementRight { get; private set; }

    public int PlacementWrong { get; private set; }

    public Guid LastAnswerId { get; private set; }

    public int RuleVersion { get; private set; }

    public int Version { get; private set; }

    // The fold to go on from, or null. An introduction counting from after the carry means none of its records count,
    // as they wouldn't if they were still there.
    public MasteryFold? FoldFor(TopicIntroduction? introduction)
    {
        if (Value is not { } value || At is not { } at)
        {
            return null;
        }

        return introduction is not null && introduction.CountsFrom > at ? null : new MasteryFold(value, at, LastCorrect, PreviousCorrect, EarlierCorrect);
    }

    // Records must be older than any that stays, uncounted ones still give the last answer
    public static MasteryCarry Fold(
        MasteryCarry? carry,
        string ownerId,
        Guid topicId,
        IReadOnlyList<LearningRecord> records,
        TopicIntroduction? introduction,
        IReadOnlyDictionary<Guid, DateTime>? excludedUntil = null,
        double start = Mastery.Start)
    {
        ArgumentNullException.ThrowIfNull(records);
        if (records.Count == 0)
        {
            throw new ArgumentException("Nothing to fold.", nameof(records));
        }

        var result = carry ?? new MasteryCarry(ownerId, topicId);
        var (_, counted) = TopicStates.Counted(TopicStates.Kept(records, excludedUntil), introduction, carry);
        var corrected = TopicStates.CorrectedStart(records, counted, start, carry, excludedUntil);
        if (Mastery.Fold(counted, corrected, carry?.FoldFor(introduction)) is { } fold && counted.Count > 0)
        {
            (result.Value, result.At, result.LastCorrect, result.PreviousCorrect, result.EarlierCorrect) =
                (fold.Value, DateTime.SpecifyKind(fold.At, DateTimeKind.Utc), fold.LastCorrect, fold.PreviousCorrect, fold.EarlierCorrect);
        }

        var placements = TopicStates.Placements(records, excludedUntil);
        var right = placements.Count(record => record.Correct);
        result.PlacementRight += right;
        result.PlacementWrong += placements.Count - right;
        result.LastAnswerId = LearningRecord.Latest(records)!.Value;
        result.RuleVersion = Mastery.RuleVersion;
        result.Version++;
        return result;
    }

    // For tests and a carry read back as stored: one folded under an older rule.
    public static MasteryCarry Restore(
        string ownerId, Guid topicId, MasteryFold? fold, Guid lastAnswerId, int ruleVersion) =>
        new(ownerId, topicId)
        {
            Value = fold?.Value,
            At = fold is null ? null : DateTime.SpecifyKind(fold.At, DateTimeKind.Utc),
            LastCorrect = fold?.LastCorrect,
            PreviousCorrect = fold?.PreviousCorrect,
            EarlierCorrect = fold?.EarlierCorrect,
            LastAnswerId = lastAnswerId,
            RuleVersion = ruleVersion,
            Version = 1,
        };
}