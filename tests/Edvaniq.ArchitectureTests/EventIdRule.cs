using System.Globalization;
using System.Text.RegularExpressions;

namespace Edvaniq.ArchitectureTests;

// Two services may share an id, their logs stay apart
internal static partial class EventIdRule
{
    // Ids below are the ones frameworks and tests like to use
    private const int First = 1000;

    public static IEnumerable<string> Violations(string root) =>
        Directory.EnumerateDirectories(Path.Combine(root, "src", "Services"))
            .Order(StringComparer.Ordinal)
            .SelectMany(service => Check(
                Path.GetFileName(service),
                Directory.EnumerateFiles(service, "*.cs", SearchOption.AllDirectories)
                    .Select(file => (Path: Path.GetRelativePath(service, file).Replace('\\', '/'), File: file))
                    .Where(item => !item.Path.Split('/').Any(part => part is "bin" or "obj"))
                    .OrderBy(item => item.Path, StringComparer.Ordinal)
                    .Select(item => (item.Path, File.ReadAllText(item.File)))
                    .ToList()));

    public static IEnumerable<string> Check(string service, IReadOnlyList<(string Path, string Source)> files)
    {
        var constants = files.SelectMany(file => Constant().Matches(file.Source))
            .ToLookup(match => match.Groups["name"].Value, match => Number(match.Groups["id"].Value));
        var uses = files.SelectMany(file => Use().Matches(file.Source)
                .Where(match => !IsComment(file.Source, match.Index))
                .Select(match => (Place: $"{file.Path}:{file.Source[..match.Index].Count(c => c == '\n') + 1}", Id: match.Groups["id"].Value)))
            .Select(use => (use.Place, use.Id, Value: ValueOf(use.Id, constants)))
            .ToList();

        return uses.Where(use => use.Value is null)
            .Select(use => $"{service}: {use.Place} has the event id {use.Id}, use a number or a const int of its own name")
            .Concat(uses.Where(use => use.Value >= First)
                .GroupBy(use => use.Value)
                .Where(group => group.Count() > 1)
                .OrderBy(group => group.Key)
                .Select(group => $"{service}: event id {group.Key} is taken more than once: {string.Join(", ", group.Select(use => use.Place))}"));
    }

    // A constant is known by its last name, null if it is unknown or has several values
    private static int? ValueOf(string id, ILookup<string, int> constants) =>
        char.IsAsciiDigit(id[0]) ? Number(id)
        : constants[id.Split('.')[^1]].Distinct().ToList() is [var value] ? value
        : null;

    private static int Number(string text) => int.Parse(text.Replace("_", "", StringComparison.Ordinal), CultureInfo.InvariantCulture);

    private static bool IsComment(string source, int index) =>
        source[(source.LastIndexOf('\n', Math.Max(index - 1, 0)) + 1)..index].TrimStart().StartsWith("//", StringComparison.Ordinal);

    [GeneratedRegex(@"\bLoggerMessage\(\s*(?:EventId\s*=\s*|(?:eventId:\s*)?(?=\d))(?<id>[\w.]+)|\bLoggerMessage\([^)""]*?\bEventId\s*=\s*(?<id>[\w.]+)|\bnew\s+EventId\(\s*(?<id>[\w.]+)|\bEventId\s+\w+\s*=\s*new\(\s*(?<id>[\w.]+)")]
    private static partial Regex Use();

    [GeneratedRegex(@"\bconst\s+int\s+(?<name>\w+)\s*=\s*(?<id>\d[\d_]*)\s*;")]
    private static partial Regex Constant();
}