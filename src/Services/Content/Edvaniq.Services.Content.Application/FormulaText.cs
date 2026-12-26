using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Edvaniq.Services.Content.Application;

// Formulas in the texts of the AI: how it writes them, and whether JSON broke one.
public static partial class FormulaText
{
    // The commands the prompts name, the clients can set more.
    public static readonly IReadOnlyList<string> Commands =
        ["frac", "sqrt", "sum", "int", "lim", "infty", "to", "cdot", "pm", "le", "ge", "ne", "approx", "text", "sin", "cos", "tan", "ln", "log"];

    // Part of every prompt that writes texts, so each word costs.
    public static readonly string Rule =
        $$"""
        Einfaches bleibt Text mit Unicode: x², H₂O, 5 m/s, a ≤ b. Nur was Brüche, Wurzeln, Summen oder Integrale braucht, steht als LaTeX in einer Zeile zwischen $ und $, mit griechischen Buchstaben und höchstens diesen Befehlen: {{string.Join(' ', Commands.Select(command => $@"\{command}"))}}. In JSON ist jeder Backslash doppelt: "$\\frac{1}{2}$". Geldbeträge stehen ohne $: 5 Euro, 5 Dollar.
        """;

    // A single backslash in JSON makes \frac a form feed and "rac", \times a tab and "imes".
    public static bool IsDamaged(string text)
    {
        if (text.AsSpan().ContainsAny('\b', '\f'))
        {
            return true;
        }

        if (!text.Contains('$') || !text.AsSpan().ContainsAny('\t', '\n', '\r'))
        {
            return false;
        }

        var prose = CodeBlock().Replace(text, "");
        return BrokenCommand().IsMatch(prose) || Dollars().Matches(prose).Any(formula => BrokenShortCommand().IsMatch(formula.Value));
    }

    // How many texts of a JSON answer hold a broken formula, 0 for anything that is no JSON.
    public static int DamagedIn(string answer)
    {
        try
        {
            using var json = JsonDocument.Parse(answer);
            return Texts(json.RootElement).Count(IsDamaged);
        }
        catch (JsonException)
        {
            return 0;
        }
    }

    // The formulas of a text, each with its dollar signs.
    public static IEnumerable<string> Of(string text) => Formulas(text).Select(formula => formula.Value);

    // Each formula as one word, its spaces are no spaces between words.
    internal static string AsWords(string text) => Replace(text, _ => "x");

    // About what a reader sees: a command counts as one sign, braces don't count.
    internal static int ShownLength(string text) =>
        Replace(text, formula => Markup().Replace(Command().Replace(formula, "x"), "")).Length;

    // The same for two texts that differ only in case, but $V$ and $v$ are two things.
    internal static string IgnoringCase(string text) => Map(text, plain => plain.ToUpperInvariant(), formula => formula);

    internal static string Map(string text, Func<string, string> plain, Func<string, string> formula)
    {
        var mapped = new StringBuilder(text.Length);
        var end = 0;
        foreach (var found in Formulas(text))
        {
            mapped.Append(plain(text[end..found.Index])).Append(formula(found.Value));
            end = found.Index + found.Length;
        }

        return mapped.Append(plain(text[end..])).ToString();
    }

    // x^{2} and x^2 are the same
    internal static string OneSpelling(string formula) =>
        SingleBraces().Replace(Spacing().Replace(formula, ""), "$1").Replace("$$", "$", StringComparison.Ordinal);

    private static string Replace(string text, Func<string, string> formula) => Map(text, plain => plain, formula);

    // Like the clients: no space inside the dollar signs, no letter or digit next to them.
    private static IEnumerable<Match> Formulas(string text) =>
        text.Contains('$')
            ? Formula().Matches(text).Where(found =>
                !found.Value.Any(char.IsWhiteSpace) || found.ValueSpan.ContainsAny(@"\^_=+-*/<>"))
            : [];

    private static IEnumerable<string> Texts(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.String => [element.GetString()!],
        JsonValueKind.Array => element.EnumerateArray().SelectMany(Texts),
        JsonValueKind.Object => element.EnumerateObject().SelectMany(property => Texts(property.Value)),
        _ => [],
    };

    [GeneratedRegex(@"(?<![\p{L}\p{Nd}\\])(?<open>\$\$?)(?!\s)(?>(?:\\.|[^\\$]){1,500})(?<!\s)\k<open>(?![\p{L}\p{Nd}])", RegexOptions.Singleline)]
    private static partial Regex Formula();

    // A broken command can stand right at the dollar sign, so spaces don't matter
    [GeneratedRegex(@"\$(?>(?:\\.|[^\\$]){1,500})\$", RegexOptions.Singleline)]
    private static partial Regex Dollars();

    [GeneratedRegex(@"^ {0,3}(?<ticks>`{3,})[^`\n]*\n.*?^ {0,3}\k<ticks>`*[ \r]*$", RegexOptions.Singleline | RegexOptions.Multiline)]
    private static partial Regex CodeBlock();

    [GeneratedRegex(@"(\t(imes|ext|heta|au|anh?|o|op|frac)|\r(ight\w*|ho)|\n(eq|otin|abla))(?![A-Za-z])")]
    private static partial Regex BrokenCommand();

    // Real words at the start of a line, so only inside a formula
    [GeneratedRegex(@"\n[eui](?![A-Za-z])")]
    private static partial Regex BrokenShortCommand();

    [GeneratedRegex(@"\\([A-Za-z]+|.)")]
    private static partial Regex Command();

    [GeneratedRegex(@"[${}^_\s]")]
    private static partial Regex Markup();

    [GeneratedRegex(@"\\(left|right)(?![A-Za-z])|\\[,;: ]|\s")]
    private static partial Regex Spacing();

    [GeneratedRegex(@"(?<=[\^_])\{(\w)\}")]
    private static partial Regex SingleBraces();
}