using Edvaniq.Client.Core;

namespace Edvaniq.Client.UI.Markdown;

// #1403: a card's question as flat text, for the names of its buttons
public static class CardName
{
    // A list of buttons stays readable
    public const int MaxLength = 80;

    // Stands for a space inside a formula, half a formula says nothing
    private const char Bound = '\uE000';

    private static readonly char[] Spaces = [' ', '\t', '\r', '\n'];

    public static string Of(CardText question)
    {
        var text = question.Plain ?? string.Join(' ', question.Parts.Select(part => SafeMarkdown.Flat(part, Bound)));
        var words = string.Join(' ', text.Split(Spaces, StringSplitOptions.RemoveEmptyEntries));
        return Short(words).Replace(Bound, ' ');
    }

    private static string Short(string words)
    {
        if (words.Length <= MaxLength)
        {
            return words;
        }

        var end = words.LastIndexOf(' ', MaxLength);
        end = end > 0 ? end : words.IndexOf(' ', MaxLength);
        return end > 0 ? $"{words[..end]} …" : words;
    }
}