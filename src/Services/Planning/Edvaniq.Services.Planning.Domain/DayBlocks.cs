using System.Security.Cryptography;
using System.Text;

namespace Edvaniq.Services.Planning.Domain;

// A block of a study day with its id and whether it is done.
public sealed record DayBlock(Guid Id, Guid LearningGoalId, Block Block, bool Done);

// an open block with a session on it, as that session has it
public sealed record StartedBlock(Guid Id, Guid LearningGoalId, Block Block);

// The blocks of one study day: the ones done that day stay as they were, the open ones come from the fresh plan (#375).
// A pure function, the same input always gives the same blocks with the same ids.
public static class DayBlocks
{
    // one goal with the whole budget
    public static IReadOnlyList<DayBlock> WithDone(
        string ownerId, Guid learningGoalId, DateOnly studyDay, IReadOnlyList<Block> fresh, IReadOnlyList<DoneBlock> done, int budgetMinutes) =>
        Of(ownerId, new GoalsDay(studyDay, [new GoalDay(learningGoalId, fresh, budgetMinutes)]), done, [], budgetMinutes);

    // done and started blocks stay, the others fill what is left of the goal's share and the day
    public static IReadOnlyList<DayBlock> Of(
        string ownerId, GoalsDay day, IReadOnlyList<DoneBlock> done, IReadOnlyList<StartedBlock> started, int budgetMinutes)
    {
        ArgumentNullException.ThrowIfNull(day);
        ArgumentNullException.ThrowIfNull(done);
        ArgumentNullException.ThrowIfNull(started);

        var finished = done.Where(block => block.StudyDay == day.StudyDay).OrderBy(block => block.DoneAt).ThenBy(block => block.Id).ToList();
        var running = started.Where(block => finished.All(entry => entry.Id != block.Id)).DistinctBy(block => block.Id).ToList();
        var runningIds = running.Select(block => block.Id).ToHashSet();
        var open = day.Goals.SelectMany(goal => WithIds(ownerId, goal.LearningGoalId, day.StudyDay, goal.Fresh)).ToList();

        foreach (var block in finished)
        {
            Replace(open, block.Id, block.LearningGoalId, block.Block, runningIds);
        }

        var kept = new List<DayBlock>();
        foreach (var block in running.Where(block => open.All(entry => entry.Id != block.Id)))
        {
            Replace(open, block.Id, block.LearningGoalId, block.Block, runningIds);
            kept.Add(new DayBlock(block.Id, block.LearningGoalId, block.Block, Done: false));
        }

        List<DayBlock> result = [.. finished.Select(block => new DayBlock(block.Id, block.LearningGoalId, block.Block, Done: true))];
        var own = running.ToDictionary(block => block.Id, block => block.Block);
        List<DayBlock> ordered =
        [
            // a started block keeps the minutes of its session
            .. kept.Concat(open)
                .Select(block => own.TryGetValue(block.Id, out var asStarted) ? block with { Block = asStarted } : block)
                .OrderBy(block => PlaceOf(block.Block)),
        ];
        var left = day.Goals.ToDictionary(goal => goal.LearningGoalId, goal => goal.Minutes);
        foreach (var block in result.Concat(ordered.Where(block => runningIds.Contains(block.Id))))
        {
            budgetMinutes -= block.Block.Minutes;
            left[block.LearningGoalId] = left.GetValueOrDefault(block.LearningGoalId) - block.Block.Minutes;
        }

        foreach (var block in ordered)
        {
            if (runningIds.Contains(block.Id))
            {
                result.Add(block);
            }
            else if (Fit(block.Block, Math.Min(budgetMinutes, left[block.LearningGoalId])) is { } fitting)
            {
                result.Add(block with { Block = fitting });
                budgetMinutes -= fitting.Minutes;
                left[block.LearningGoalId] -= fitting.Minutes;
            }
        }

        return result;
    }

    // only learn blocks are cut, and never below one step
    private static Block? Fit(Block block, int room) =>
        block.Minutes <= room ? block
        : block.Kind == BlockKind.Learn && room >= StudyPlanner.Step ? block with { Minutes = room }
        : null;

    // reviews of all goals come before the first learn block
    public static int PlaceOf(Block block) => block.Kind == BlockKind.Review ? 0 : 1;

    // takes the block out by its id, or else one like it, but never one with a session of its own
    private static void Replace(List<DayBlock> open, Guid id, Guid learningGoalId, Block block, HashSet<Guid> runningIds)
    {
        var match = open.FindIndex(entry => entry.Id == id);
        if (match < 0)
        {
            // a goal has one review a day, on whatever topic the fresh plan picks by now
            match = open.FindIndex(entry => entry.LearningGoalId == learningGoalId && entry.Block.Kind == block.Kind
                && (block.Kind == BlockKind.Review || entry.Block.TopicId == block.TopicId) && !runningIds.Contains(entry.Id));
        }

        if (match >= 0)
        {
            open.RemoveAt(match);
        }
    }

    // The blocks of a fresh plan with their ids, all open.
    public static List<DayBlock> WithIds(string ownerId, Guid learningGoalId, DateOnly studyDay, IReadOnlyList<Block> blocks)
    {
        var seen = new Dictionary<(Guid, BlockKind), int>();
        var result = new List<DayBlock>(blocks.Count);
        foreach (var block in blocks)
        {
            var key = (block.TopicId, block.Kind);
            var occurrence = seen.GetValueOrDefault(key);
            seen[key] = occurrence + 1;
            result.Add(new DayBlock(IdFor(ownerId, learningGoalId, studyDay, block.TopicId, block.Kind, occurrence), learningGoalId, block, Done: false));
        }

        return result;
    }

    // A name-based UUID (RFC 9562, version 8): the n-th block of a topic and kind on a day of a goal always has the same
    // id, so a session started on it and the block it finishes are the same. Anyone who knows the inputs can work it
    // out, so it never guards anything: who sees a block is up to the owner filter alone.
    public static Guid IdFor(string ownerId, Guid learningGoalId, DateOnly studyDay, Guid topicId, BlockKind kind, int occurrence)
    {
        ArgumentException.ThrowIfNullOrEmpty(ownerId);
        var name = $"edvaniq:block:{ownerId}:{learningGoalId:N}:{studyDay:yyyy-MM-dd}:{topicId:N}:{kind}:{occurrence}";
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(name));
        var bytes = hash.AsSpan(0, 16);
        bytes[6] = (byte)((bytes[6] & 0x0F) | 0x80);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
        return new Guid(bytes, bigEndian: true);
    }
}