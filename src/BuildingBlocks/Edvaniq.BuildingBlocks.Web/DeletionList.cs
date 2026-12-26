using System.Text.Json;
using System.Text.Json.Serialization;

using Edvaniq.BuildingBlocks.Application;

namespace Edvaniq.BuildingBlocks.Web;

// One JSON object per line. The count at the end gives a cut off list away.
internal static class DeletionList
{
    private const string End = "end";

    private static readonly TimeSpan ClockTolerance = TimeSpan.FromMinutes(5);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    public static void Write(TextWriter output, IEnumerable<(string Kind, DeletionEntry Entry)> entries)
    {
        var count = 0;
        foreach (var (kind, entry) in entries)
        {
            output.WriteLine(JsonSerializer.Serialize(new Line(kind, entry.Key, entry.DeletedAt, entry.Choice), Json));
            count++;
        }

        output.WriteLine(JsonSerializer.Serialize(new Line(End, Count: count), Json));
    }

    // Takes the exports of several services in a row.
    public static Dictionary<string, List<DeletionEntry>> Read(TextReader input, Func<string, string, bool> isKey, DateTime now)
    {
        var merged = new Dictionary<(string Kind, string Key), DeletionEntry>();
        var (number, open, ended) = (0, 0, false);
        while (input.ReadLine() is { } text)
        {
            number++;
            var line = Parse(text, number);
            ended = line.Kind == End;
            if (ended)
            {
                Require(line.Count == open && line is { Key: null, DeletedAt: null }, number, "its export is not complete");
                open = 0;
                continue;
            }

            Require(line is { Key: not null, DeletedAt.Kind: DateTimeKind.Utc, Count: null }, number, "it needs a key and a time in UTC");
            Require(line.DeletedAt <= now + ClockTolerance, number, "it is from the future");
            Require(isKey(line.Kind!, line.Key!), number, "this service does not know the kind or its key is wrong");
            open++;
            var entry = new DeletionEntry(line.Key!, line.DeletedAt!.Value, line.Choice);
            merged[(line.Kind!, line.Key!)] = merged.TryGetValue((line.Kind!, line.Key!), out var other) ? Merge(entry, other) : entry;
        }

        Require(ended, number, "the list ends too early");
        return merged.GroupBy(item => item.Key.Kind, item => item.Value).ToDictionary(kind => kind.Key, kind => kind.ToList());
    }

    // Each service has its own time, and often just one knows the choice.
    private static DeletionEntry Merge(DeletionEntry one, DeletionEntry other) =>
        new(one.Key, one.DeletedAt < other.DeletedAt ? one.DeletedAt : other.DeletedAt,
            one.Choice is null ? other.Choice : one.Choice.Value || other.Choice == true);

    private static Line Parse(string text, int number)
    {
        try
        {
            var line = JsonSerializer.Deserialize<Line>(text, Json);
            Require(line?.Kind is not null, number, "it has no kind");
            return line!;
        }
        catch (JsonException)
        {
            throw new FormatException($"Line {number} is wrong: it is no entry of a deletion list.");
        }
    }

    private static void Require(bool condition, int number, string problem)
    {
        if (!condition)
        {
            throw new FormatException($"Line {number} is wrong: {problem}.");
        }
    }

    private sealed record Line(string? Kind, string? Key = null, DateTime? DeletedAt = null, bool? Choice = null, int? Count = null);
}