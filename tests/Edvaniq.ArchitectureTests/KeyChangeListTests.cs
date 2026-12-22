using System.Text.RegularExpressions;

namespace Edvaniq.ArchitectureTests;

// Processes that check tokens keep the keys in memory, a key change restarts each of them.
public partial class KeyChangeListTests
{
    [Fact]
    public void KeyChange_NamesEveryProcessThatChecksTokens()
    {
        var source = Path.Combine(Repository.Root, "src");
        var checking = Directory.EnumerateFiles(source, "Program.cs", SearchOption.AllDirectories)
            .Where(file => File.ReadAllText(file).Contains(".AddTokenValidation(", StringComparison.Ordinal))
            .Select(file => ProcessName(Path.GetFileName(Path.GetDirectoryName(file)!)))
            .Order(StringComparer.Ordinal)
            .ToList();

        var section = Section().Match(File.ReadAllText(Path.Combine(Repository.Root, "docs", "tokens.md"))).Value;
        var line = section.Split('\n').Single(text => text.Contains("prüfen Tokens", StringComparison.Ordinal));
        var named = Name().Matches(line).Select(match => match.Groups[1].Value).Order(StringComparer.Ordinal).ToList();

        Assert.Contains("gateway", checking);
        Assert.Equal(checking, named);
    }

    // As Directory.Build.props names the image.
    private static string ProcessName(string project) =>
        project.Replace("Edvaniq.Services.", "").Replace("Edvaniq.", "").Replace('.', '-').ToLowerInvariant();

    [GeneratedRegex(@"^## Schlüssel tauschen.*?(?=^## )", RegexOptions.Multiline | RegexOptions.Singleline)]
    private static partial Regex Section();

    [GeneratedRegex("`([a-z-]+)`")]
    private static partial Regex Name();
}