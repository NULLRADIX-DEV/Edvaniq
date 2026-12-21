using System.Text.RegularExpressions;

namespace Edvaniq.ArchitectureTests;

// non-goals.md: no field asks for real names, schools or health, judged by labels and attributes
internal static partial class ClientPersonalFieldsRule
{
    public static IEnumerable<string> Violations(string root) =>
        Directory.EnumerateFiles(Path.Combine(root, "src", "Clients"), "*", SearchOption.AllDirectories)
            .Where(file => Path.GetExtension(file) == ".razor" || Path.GetFileName(file) == "FeedbackTexts.cs")
            .Select(file => Path.GetRelativePath(root, file).Replace('\\', '/'))
            .Where(path => !path.Split('/').Any(part => part is "bin" or "obj"))
            .Order(StringComparer.Ordinal)
            .SelectMany(path => Check(path, File.ReadAllLines(Path.Combine(root, path))));

    public static IEnumerable<string> Check(string path, string[] lines)
    {
        var naming = path.EndsWith(".cs", StringComparison.Ordinal) ? LabelConstant() : FieldAttribute();
        for (var index = 0; index < lines.Length; index++)
        {
            foreach (Match match in naming.Matches(lines[index]))
            {
                var value = match.Groups["value"].Value;
                if (Personal().IsMatch(value) || (match.Groups["attribute"].Value == "autocomplete" && value.Trim() == "name"))
                {
                    yield return $"{path}:{index + 1} asks for \"{value.Trim()}\"";
                }
            }
        }
    }

    [GeneratedRegex(@"(?<attribute>\b(?:Label|id|Id|name|autocomplete|for))\s*=\s*""(?<value>[^""@]*)""|<label[^>]*>(?<value>[^<@]*)")]
    private static partial Regex FieldAttribute();

    [GeneratedRegex(@"const string \w*Label\w*\s*=\s*""(?<value>[^""]*)""")]
    private static partial Regex LabelConstant();

    [GeneratedRegex(
        @"vorname|nachname|klarname|familienname|schule|schulname|gesundheit|krankheit|diagnose|geburt|first.?name|last.?name|given-name|family-name|school|health|bday|birth",
        RegexOptions.IgnoreCase)]
    private static partial Regex Personal();
}