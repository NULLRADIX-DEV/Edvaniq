namespace Edvaniq.Client.UI.Markdown;

public enum CodeKind
{
    Plain,
    Keyword,
    Text,
    Comment,
    Number,
}

public readonly record struct CodePiece(CodeKind Kind, string Text);

// Colors for code, no parser. One pass from left to right, the pieces add up to the code.
public static class CodeHighlight
{
    // longer code stays plain, each piece is an element on the page
    public const int MaxLength = 10_000;

    public static IReadOnlyList<CodePiece> Of(string code, string? language) =>
        code.Length <= MaxLength && language is not null && Languages.TryGetValue(language, out var known)
            ? OrPlain(code, () => new Scan(code, known).Pieces())
            : [new(CodeKind.Plain, code)];

    // a mistake in the colors never costs the code itself
    public static IReadOnlyList<CodePiece> OrPlain(string code, Func<IReadOnlyList<CodePiece>> highlight)
    {
        try
        {
            var pieces = highlight();
            if (string.Concat(pieces.Select(piece => piece.Text)) == code)
            {
                return pieces;
            }
        }
        catch (Exception)
        {
        }

        return [new(CodeKind.Plain, code)];
    }

    private sealed record Language(
        HashSet<string> Keywords,
        string LineComment,
        bool BlockComments,
        string Quotes,
        string LongQuotes = "",
        bool TripleQuotes = false,
        bool Escapes = true,
        bool Verbatim = false);

    private static readonly Language Python = new(
        Words("False None True and as assert async await break case class continue def del elif else except finally for from global if import in is lambda match nonlocal not or pass raise return try while with yield"),
        "#", BlockComments: false, "\"'", TripleQuotes: true);

    private static readonly Language CSharp = new(
        Words("abstract as async await base bool break byte case catch char checked class const continue decimal default delegate do double else enum event explicit extern false finally fixed float for foreach get goto if implicit in init int interface internal is lock long namespace new null object operator out override params private protected public readonly record ref required return sbyte sealed set short sizeof static string struct switch this throw true try typeof uint ulong unchecked unsafe ushort using var virtual void volatile when where while with yield"),
        "//", BlockComments: true, "\"'", TripleQuotes: true, Verbatim: true);

    private static readonly Language Java = new(
        Words("abstract assert boolean break byte case catch char class const continue default do double else enum extends false final finally float for goto if implements import instanceof int interface long native new null package permits private protected public record return sealed short static strictfp super switch synchronized this throw throws transient true try var void volatile while yield"),
        "//", BlockComments: true, "\"'", TripleQuotes: true);

    private static readonly Language Script = new(
        Words("abstract any as async await boolean break case catch class const continue debugger declare default delete do else enum export extends false finally for from function if implements import in instanceof interface keyof let namespace never new null number of private protected public readonly return static string super switch this throw true try type typeof undefined unknown var void while with yield"),
        "//", BlockComments: true, "\"'", LongQuotes: "`");

    private static readonly Language Sql = new(
        new HashSet<string>(
            Words("add all alter and as asc auto_increment avg begin between bigint boolean by cascade case char check column commit constraint count create cross database date datetime decimal default delete desc distinct drop else end exists false foreign from full group having if in index inner insert int integer into is join key left like limit max min not null offset on or order outer primary references right rollback select set sum table text then timestamp transaction true union unique update values varchar view when where with"),
            StringComparer.OrdinalIgnoreCase),
        "--", BlockComments: true, "", LongQuotes: "'\"`", Escapes: false);

    private static readonly Dictionary<string, Language> Languages = new(StringComparer.OrdinalIgnoreCase)
    {
        ["python"] = Python,
        ["py"] = Python,
        ["csharp"] = CSharp,
        ["cs"] = CSharp,
        ["c#"] = CSharp,
        ["java"] = Java,
        ["javascript"] = Script,
        ["js"] = Script,
        ["typescript"] = Script,
        ["ts"] = Script,
        ["sql"] = Sql,
        ["mysql"] = Sql,
    };

    private static HashSet<string> Words(string words) => [.. words.Split(' ')];

    private sealed class Scan(string code, Language language)
    {
        private readonly List<(CodeKind Kind, int Start)> runs = [];
        private int at;

        public IReadOnlyList<CodePiece> Pieces()
        {
            while (at < code.Length)
            {
                var start = at;
                var kind = Next();
                if (runs.Count == 0 || runs[^1].Kind != kind)
                {
                    runs.Add((kind, start));
                }
            }

            return [.. runs.Select((run, index) =>
                new CodePiece(run.Kind, code[run.Start..(index + 1 < runs.Count ? runs[index + 1].Start : code.Length)]))];
        }

        // Every branch moves on and none looks back, the time grows with the length only.
        private CodeKind Next()
        {
            var current = code[at];
            if (Here(language.LineComment))
            {
                To(code.IndexOf('\n', at), 0);
                return CodeKind.Comment;
            }

            if (language.BlockComments && Here("/*"))
            {
                To(code.IndexOf("*/", at + 2, StringComparison.Ordinal), 2);
                return CodeKind.Comment;
            }

            if (language.LongQuotes.Contains(current))
            {
                Quoted(current, lines: true, language.Escapes);
                return CodeKind.Text;
            }

            if (language.Quotes.Contains(current))
            {
                if (language.TripleQuotes && at + 2 < code.Length && code[at + 1] == current && code[at + 2] == current)
                {
                    To(code.IndexOf(new string(current, 3), at + 3, StringComparison.Ordinal), 3);
                }
                else
                {
                    var verbatim = language.Verbatim && current == '"' && at > 0 && (code[at - 1] == '@' || (code[at - 1] == '$' && at > 1 && code[at - 2] == '@'));
                    Quoted(current, lines: verbatim, language.Escapes && !verbatim);
                }

                return CodeKind.Text;
            }

            if (char.IsAsciiDigit(current))
            {
                do
                {
                    at++;
                }
                while (at < code.Length
                    && (char.IsAsciiLetterOrDigit(code[at]) || code[at] == '_'
                        || (code[at] == '.' && at + 1 < code.Length && char.IsAsciiDigit(code[at + 1]))));
                return CodeKind.Number;
            }

            if (InWord(current))
            {
                var start = at;
                while (at < code.Length && InWord(code[at]))
                {
                    at++;
                }

                return language.Keywords.Contains(code[start..at]) ? CodeKind.Keyword : CodeKind.Plain;
            }

            at++;
            return CodeKind.Plain;
        }

        private static bool InWord(char character) => char.IsLetterOrDigit(character) || character == '_';

        private bool Here(string text) => string.CompareOrdinal(code, at, text, 0, text.Length) == 0;

        // an end that is missing colors the rest
        private void To(int end, int length) => at = end < 0 ? code.Length : end + length;

        private void Quoted(char quote, bool lines, bool escapes)
        {
            for (at++; at < code.Length; at++)
            {
                if (code[at] == quote)
                {
                    at++;
                    return;
                }

                if (code[at] == '\n' && !lines)
                {
                    return;
                }

                if (escapes && code[at] == '\\' && at + 1 < code.Length && (lines || code[at + 1] != '\n'))
                {
                    at++;
                }
            }
        }
    }
}