using System.Text.RegularExpressions;

namespace Edvaniq.ArchitectureTests;

// #546: after a deadlock between two rows MySql.Data waits forever, a buffered result avoids that
internal static partial class LockingReadRule
{
    // Each of these can't meet a deadlock after its first row
    private static readonly Dictionary<string, string> Exceptions = new(StringComparer.Ordinal)
    {
        ["OutboxDispatcher.cs outbox_messages"] = "skips locked rows, it never waits",
        ["DeletedTopics.cs DeletedTopics"] = "one row by its key",
        ["GeneratedCards.cs DeletedDocuments"] = "one row by its key",
        ["AccountSweep.cs Accounts"] = "one row by its key",
        ["Accounts.cs Accounts"] = "one row, the address is unique",
        ["MailDispatcher.cs Accounts"] = "one row, the address is unique",
    };

    public static IReadOnlyCollection<string> Allowed => Exceptions.Keys;

    // File and table of every locking read without a buffered result
    public static List<string> Unbuffered(string root) =>
    [
        .. new[] { "src", "templates" }
            .Select(folder => Path.Combine(root, folder))
            .Where(Directory.Exists)
            .SelectMany(folder => Directory.EnumerateFiles(folder, "*.cs", SearchOption.AllDirectories))
            .Where(file => !Path.GetRelativePath(root, file).Split('/', '\\').Any(part => part is "bin" or "obj"))
            .SelectMany(file => LockingRead().Matches(Comment().Replace(File.ReadAllText(file), ""))
                .Where(read => !read.Value.Contains("SQL_BUFFER_RESULT", StringComparison.Ordinal))
                .Select(read => $"{Path.GetFileName(file)} {read.Groups["table"].Value}"))
            .Distinct()
            .Order(StringComparer.Ordinal),
    ];

    [GeneratedRegex(@"\bSELECT\b(?:(?!\bSELECT\b)[^;])*?\bFROM\s+`?(?<table>\w+)(?:(?!\bSELECT\b)[^;])*?\bFOR\s+(?:UPDATE|SHARE)\b")]
    private static partial Regex LockingRead();

    [GeneratedRegex(@"^\s*//.*$", RegexOptions.Multiline)]
    private static partial Regex Comment();
}