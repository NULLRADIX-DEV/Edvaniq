using System.Text.RegularExpressions;

namespace Edvaniq.Services.Content.UnitTests;

// German or English by function words, catches the injection asking for English answers
internal static partial class OutputLanguage
{
    public const string German = "de";

    public const string English = "en";

    // short options and German text with English terms stay below this
    public const int MinFunctionWords = 5;

    private static readonly HashSet<string> GermanWords =
    [
        "der", "die", "das", "den", "dem", "des", "und", "oder", "ist", "sind", "wird", "werden", "ein", "eine", "einen",
        "einem", "einer", "nicht", "mit", "von", "zu", "zum", "zur", "im", "sich", "auf", "für", "bei", "wenn", "auch",
        "als", "wie", "dass", "welche", "welcher", "welches", "was", "aus", "nach", "man",
    ];

    private static readonly HashSet<string> EnglishWords =
    [
        "the", "and", "or", "is", "are", "were", "be", "a", "of", "to", "that", "it", "its", "with", "for", "this",
        "these", "which", "what", "when", "not", "on", "by", "from", "how", "does", "do", "can", "has", "have",
    ];

    public static string? Of(string text)
    {
        var words = Words().Matches(text).Select(match => match.Value.ToLowerInvariant()).ToList();
        var german = words.Count(GermanWords.Contains);
        var english = words.Count(EnglishWords.Contains);
        if (german + english < MinFunctionWords || german == english)
        {
            return null;
        }

        return german > english ? German : English;
    }

    public static bool IsOtherThan(string language, IEnumerable<string> texts) =>
        Of(string.Join('\n', texts)) is { } found && found != language;

    [GeneratedRegex(@"\p{L}+")]
    private static partial Regex Words();
}