using System.Globalization;
using System.Text.RegularExpressions;

namespace Edvaniq.Client.UnitTests;

// WCAG 2.1 AA: text needs a contrast of at least 4.5:1 to its background, borders and controls at least 3:1.
// The colors come straight from the tokens in edvaniq.css, so a new shade cannot slip in below the line.
public sealed partial class ContrastTests
{
    private const string Dark = ":root {";
    private const string Light = ":root[data-theme=\"light\"] {";

    public static TheoryData<string, string, double> Pairs => new()
    {
        { "--color-ink", "--color-paper", 4.5 },
        { "--color-ink", "--color-surface", 4.5 },
        { "--color-ink-muted", "--color-paper", 4.5 },
        { "--color-ink-muted", "--color-surface", 4.5 },
        { "--color-accent", "--color-paper", 4.5 },
        { "--color-accent", "--color-surface", 4.5 },
        { "--color-accent-hover", "--color-surface", 4.5 },
        { "--color-on-accent", "--color-accent", 4.5 },
        { "--color-on-accent", "--color-accent-hover", 4.5 },
        { "--color-on-highlight", "--color-highlight", 4.5 },
        { "--color-on-alert-surface", "--color-alert-surface", 4.5 },
        { "--color-accent", "--color-alert-surface", 3.0 },
        { "--color-alert", "--color-alert-surface", 3.0 },
        { "--color-on-right-surface", "--color-right-surface", 4.5 },
        { "--color-right", "--color-right-surface", 3.0 },
        { "--color-on-wrong-surface", "--color-wrong-surface", 4.5 },
        { "--color-ink", "--color-picked", 4.5 },
        { "--color-right", "--color-surface", 4.5 },
        // building blocks: an invalid field on page and field, the glyph of each symbol on its shape
        { "--color-alert", "--color-paper", 4.5 },
        { "--color-alert", "--color-surface", 4.5 },
        { "--color-surface", "--color-right", 3.0 },
        { "--color-surface", "--color-alert", 3.0 },
        // the frame of a field
        { "--color-edge", "--color-paper", 3.0 },
        { "--color-edge", "--color-surface", 3.0 },
        // code blocks
        { "--color-code-keyword", "--color-paper", 4.5 },
        { "--color-code-text", "--color-paper", 4.5 },
        { "--color-code-comment", "--color-paper", 4.5 },
        { "--color-code-number", "--color-paper", 4.5 },
    };

    [Theory]
    [MemberData(nameof(Pairs))]
    public void Pair_HasEnoughContrast(string foreground, string background, double minimum)
    {
        foreach (var theme in (string[])[Dark, Light])
        {
            var colors = Tokens(theme);

            var ratio = Contrast(colors[foreground], colors[background]);

            Assert.True(ratio >= minimum, $"{foreground} on {background} in {theme} {ratio:F2}:1, needs {minimum}:1");
        }
    }

    // The outline carries the shape on light, the fill on dark. One of the two has to stand out.
    [Theory]
    [InlineData(Dark)]
    [InlineData(Light)]
    public void Warning_StandsOutByFillOrOutline(string theme)
    {
        var colors = Tokens(theme);

        var ratio = Math.Max(
            Contrast(colors["--color-highlight"], colors["--color-surface"]),
            Contrast(colors["--color-on-highlight"], colors["--color-surface"]));

        Assert.True(ratio >= 3.0, $"Warning in {theme} {ratio:F2}:1, needs 3:1");
    }

    [Fact]
    public void BothThemes_SetTheSameColors() => Assert.Equal(Tokens(Dark).Keys.Order(), Tokens(Light).Keys.Order());

    // A wrong path would only show as the fallback font.
    [Fact]
    public void Fonts_AreShipped()
    {
        var files = FontFile().Matches(Css()).Select(match => match.Groups["file"].Value).ToList();

        Assert.NotEmpty(files);
        Assert.All(files, file => Assert.True(File.Exists(Path.Combine(Folder, file)), $"{file} is missing"));
    }

    // Two known values from the WCAG examples, so the formula itself is checked too.
    [Fact]
    public void Contrast_MatchesKnownValues()
    {
        Assert.Equal(21.0, Contrast("000000", "ffffff"), precision: 2);
        Assert.Equal(4.54, Contrast("767676", "ffffff"), precision: 2);
    }

    private static double Contrast(string first, string second)
    {
        var lighter = Math.Max(Luminance(first), Luminance(second));
        var darker = Math.Min(Luminance(first), Luminance(second));
        return (lighter + 0.05) / (darker + 0.05);
    }

    private static double Luminance(string hex)
    {
        double Channel(int offset)
        {
            var value = int.Parse(hex.AsSpan(offset, 2), NumberStyles.HexNumber) / 255.0;
            return value <= 0.03928 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
        }

        return 0.2126 * Channel(0) + 0.7152 * Channel(2) + 0.0722 * Channel(4);
    }

    private static string Folder => Path.Combine(Repository.Root, "src", "Clients", "Edvaniq.Client.DesignSystem", "wwwroot");

    private static string Css() => File.ReadAllText(Path.Combine(Folder, "edvaniq.css"));

    // The colors of the first block with this selector.
    private static Dictionary<string, string> Tokens(string selector)
    {
        var css = Css();
        var start = css.IndexOf(selector, StringComparison.Ordinal);
        Assert.True(start >= 0, $"edvaniq.css has no block {selector}");
        return ColorToken().Matches(css[start..css.IndexOf('}', start)])
            .ToDictionary(match => match.Groups["name"].Value, match => match.Groups["hex"].Value);
    }

    [GeneratedRegex(@"url\(""(?<file>fonts/[^""]+)""\)")]
    private static partial Regex FontFile();

    [GeneratedRegex(@"(?<name>--[\w-]+):\s*#(?<hex>[0-9a-fA-F]{6})\s*;")]
    private static partial Regex ColorToken();
}