using System.Security.Cryptography;
using System.Text;

namespace Edvaniq.Services.Planning.Domain;

// A block of a study day with its id and whether it is done.
public sealed record DayBlock(Guid Id, Guid LearningGoalId, Block Block, bool Done);

// an open block with a session on it, as that session has it
public sealed record StartedBlock(Guid Id, Guid LearningGoalId, Block Block)
{
    // false once its session was broken off
    public bool Running { get; init; }
}

// The blocks of one study day: the ones done that day stay as they were, the open ones come from the fresh plan (#375).
// A pure function, the same input always gives the same blocks with the same ids.
public static class DayBlocks
{
    // a later day, nothing is done or started there
    public static IReadOnlyList<DayBlock> Of(string ownerId, GoalsDay day)
    {
        ArgumentNullException.ThrowIfNull(day);
        return [.. day.Goals.SelectMany(goal => WithIds(ownerId, goal.LearningGoalId, day.StudyDay, goal.Fresh)).OrderBy(block => PlaceOf(block.Block))];
    }

    // one goal with the whole budget
    public static IReadOnlyList<DayBlock> WithDone(
        string ownerId,
        Guid learningGoalId,
        DateOnly today,
        IReadOnlyList<Block> fresh,
        IReadOnlyList<DoneBlock> done,
        int budgetMinutes,
        IReadOnlyDictionary<Guid, TopicStanding>? standings = null) =>
        Today(
            ownerId,
            today,
            [new GoalCandidates(new GoalDay(learningGoalId, fresh, budgetMinutes), ExamDay: null)],
            standings ?? new Dictionary<Guid, TopicStanding>(),
            done,
            [],
            budgetMinutes);

    // done, started and held blocks stay, the rule fills what is left of each share and the day
    public static IReadOnlyList<DayBlock> Today(
        string ownerId,
        DateOnly today,
        IReadOnlyCollection<GoalCandidates> goals,
        IReadOnlyDictionary<Guid, TopicStanding> standings,
        IReadOnlyList<DoneBlock> done,
        IReadOnlyList<StartedBlock> started,
        int budgetMinutes,
        IReadOnlyList<DayBlock>? held = null)
    {
        ArgumentNullException.ThrowIfNull(goals);
        ArgumentNullException.ThrowIfNull(done);
        ArgumentNullException.ThrowIfNull(started);

        var finished = done.Where(block => block.StudyDay == today).OrderBy(block => block.DoneAt).ThenBy(block => block.Id).ToList();
        var running = started.Where(block => finished.All(entry => entry.Id != block.Id)).DistinctBy(block => block.Id).ToList();
        var runningIds = running.Select(block => block.Id).ToHashSet();
        var open = goals.SelectMany(goal => WithIds(ownerId, goal.Day.LearningGoalId, today, goal.Day.Fresh)).ToList();

        // a started block keeps the minutes of its session
        List<DayBlock> result =
        [
            .. finished.Select(block => new DayBlock(block.Id, block.LearningGoalId, block.Block, Done: true)),
            .. running.OrderBy(block => PlaceOf(block.Block)).Select(block => new DayBlock(block.Id, block.LearningGoalId, block.Block, Done: false)),
        ];
        var kept = (held ?? []).ToList();
        foreach (var block in result)
        {
            Replace(kept, block, runningIds);
            Replace(open, block, runningIds);
        }

        var begun = result.Count;
        result.AddRange(kept.OrderBy(block => PlaceOf(block.Block)));
        foreach (var block in kept)
        {
            // a longer block in the fresh plan leaves its rest to fill the day
            if (Replace(open, block, runningIds) is { } fresh && fresh.Block.Kind == BlockKind.Learn && fresh.Block.Minutes - block.Block.Minutes >= StudyPlanner.Step)
            {
                var ids = result.Concat(open).Append(fresh).Select(entry => entry.Id).ToHashSet();
                var id = Enumerable.Range(0, int.MaxValue)
                    .Select(occurrence => IdFor(ownerId, fresh.LearningGoalId, today, fresh.Block.TopicId, BlockKind.Learn, occurrence))
                    .First(free => !ids.Contains(free));
                open.Add(fresh with { Id = id, Block = fresh.Block with { Minutes = fresh.Block.Minutes - block.Block.Minutes } });
            }
        }

        var used = result.ToLookup(block => block.LearningGoalId, block => block.Block.Minutes);
        List<GoalCandidates> rest =
        [
            .. goals.Select(goal => goal with
            {
                Day = goal.Day with
                {
                    Fresh = [.. open.Where(block => block.LearningGoalId == goal.Day.LearningGoalId).Select(block => block.Block)],
                    Minutes = goal.Day.Minutes - used[goal.Day.LearningGoalId].Sum(),
                },
            }),
        ];
        foreach (var picked in TodayPick.Of(rest, standings, budgetMinutes - result.Sum(block => block.Block.Minutes), today))
        {
            // back to its id, a block below one step was never cut
            var planned = open.First(block => block.LearningGoalId == picked.LearningGoalId
                && block.Block.TopicId == picked.Block.TopicId
                && block.Block.Kind == picked.Block.Kind
                && (block.Block.Minutes == picked.Block.Minutes || (block.Block.Minutes > picked.Block.Minutes && picked.Block.Minutes >= StudyPlanner.Step)));
            open.Remove(planned);
            result.Add(planned with { Block = picked.Block });
        }

        return [.. result.Take(begun), .. result.Skip(begun).OrderBy(block => PlaceOf(block.Block))];
    }

    // a goal has a review from its second day on, one without any only learned new topics
    public static IReadOnlySet<Guid> IntroducedToday(Guid learningGoalId, DateOnly today, IEnumerable<DoneBlock> done)
    {
        var own = done.Where(block => block.LearningGoalId == learningGoalId && block.StudyDay == today).ToList();
        return own.Any(block => block.Kind == BlockKind.Review) ? new HashSet<Guid>() : own.Select(block => block.TopicId).ToHashSet();
    }

    // null while today's review is still open
    public static Guid? TodaysReview(Guid learningGoalId, DateOnly today, IEnumerable<DoneBlock> done, IEnumerable<StartedBlock> started) =>
        done.Where(block => block.LearningGoalId == learningGoalId && block.StudyDay == today).Select(block => block.Block)
            .Concat(started.Where(block => block.LearningGoalId == learningGoalId).Select(block => block.Block))
            .FirstOrDefault(block => block.Kind == BlockKind.Review)?.TopicId;

    // reviews of all goals come before the first learn block
    public static int PlaceOf(Block block) => block.Kind == BlockKind.Review ? 0 : 1;

    // takes the block out by its id, or else one like it, but never one with a session of its own
    private static DayBlock? Replace(List<DayBlock> open, DayBlock taken, HashSet<Guid> runningIds)
    {
        var match = open.FindIndex(entry => entry.Id == taken.Id);
        if (match < 0)
        {
            // a goal has one review a day, on whatever topic the fresh plan picks by now
            match = open.FindIndex(entry => entry.LearningGoalId == taken.LearningGoalId && entry.Block.Kind == taken.Block.Kind
                && (taken.Block.Kind == BlockKind.Review || entry.Block.TopicId == taken.Block.TopicId) && !runningIds.Contains(entry.Id));
        }

        if (match < 0)
        {
            return null;
        }

        var replaced = open[match];
        open.RemoveAt(match);
        return replaced;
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