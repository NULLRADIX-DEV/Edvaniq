using System.Text.RegularExpressions;

namespace Edvaniq.Client.UnitTests;

// #571: Safari with VoiceOver drops the list from one without markers, the role brings it back
public sealed partial class ListRoleTests
{
    private static readonly string Clients = Path.Combine(Repository.Root, "src", "Clients");

    public static TheoryData<string> Views { get; } =
        [.. Directory.EnumerateFiles(Clients, "*.razor.css", SearchOption.AllDirectories)
            .Where(file => !file.Split(Path.DirectorySeparatorChar).Any(part => part is "bin" or "obj"))
            .Where(file => Bare(file).Count > 0)
            .Select(file => Path.GetRelativePath(Clients, file).Replace('\\', '/')).Order()];

    [Theory]
    [MemberData(nameof(Views))]
    public void AListWithoutMarkers_SaysItIsAList(string view)
    {
        var css = Path.Combine(Clients, view);
        var bare = Bare(css);
        var lists = Lists().Matches(File.ReadAllText(css[..^".css".Length])).Select(match => match.Value)
            .Where(tag => bare.Any(selector => Hits(selector, tag))).ToList();

        Assert.NotEmpty(lists);
        Assert.All(lists, tag => Assert.Contains("role=\"list\"", tag, StringComparison.Ordinal));
    }

    // The last part of each selector that takes the markers away, a summary is no list
    private static List<string> Bare(string css) =>
        [.. Rules().Matches(File.ReadAllText(css))
            .Where(rule => rule.Groups["body"].Value.Contains("list-style: none", StringComparison.Ordinal))
            .SelectMany(rule => rule.Groups["selector"].Value.Split(','))
            .Select(selector => selector.Trim().Split(' ')[^1])
            .Where(last => last != "summary")];

    private static bool Hits(string selector, string tag) => selector.StartsWith('.')
        ? ClassOf().Match(tag).Groups["names"].Value.Split(' ').Contains(selector[1..])
        : tag.StartsWith($"<{selector}", StringComparison.Ordinal);

    [GeneratedRegex("""(?<selector>[^{}/]+)\{(?<body>[^{}]*)\}""")]
    private static partial Regex Rules();

    [GeneratedRegex("""<(ul|ol)\b(?:[^>"]|"[^"]*")*>""")]
    private static partial Regex Lists();

    [GeneratedRegex("""class="(?<names>[^"]*)["]""")]
    private static partial Regex ClassOf();
}