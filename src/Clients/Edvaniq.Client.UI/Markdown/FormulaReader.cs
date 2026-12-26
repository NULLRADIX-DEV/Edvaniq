namespace Edvaniq.Client.UI.Markdown;

// Reads the small part of LaTeX the app can set, null for anything else, never an exception.
public sealed class FormulaReader
{
    public const int MaxLength = 500;

    public const int MaxDepth = 12;

    // Three letters in a row are a word, keeps prices in a sentence as text
    private const int WordLength = 3;

    private readonly string source;
    private int position;

    private FormulaReader(string source) => this.source = source;

    private enum End
    {
        Text,
        Brace,
        Bracket,
        Right,
    }

    public static FormulaNode? Read(string source) =>
        source.Length <= MaxLength && new FormulaReader(source).Row(End.Text, 0) is { Width: > 0 } formula ? formula : null;

    private char Current => position < source.Length ? source[position] : '\0';

    private FormulaNode? Row(End end, int depth)
    {
        if (depth > MaxDepth)
        {
            return null;
        }

        var items = new List<FormulaNode>();
        while (true)
        {
            SkipBlanks();
            if (AtEnd(end))
            {
                return FormulaNode.Row(items);
            }

            if (Scripted(depth, out var isFunction) is not { } item)
            {
                return null;
            }

            items.Add(item);
            SkipBlanks();
            if (isFunction && Current is not ('(' or '\0' or '}' or ')'))
            {
                items.Add(FormulaSymbols.Spaces[","]);
            }
        }
    }

    private bool AtEnd(End end) => end switch
    {
        End.Text => position == source.Length,
        End.Brace => Current == '}',
        End.Bracket => Current == ']',
        _ => source.AsSpan(position).StartsWith("\\right", StringComparison.Ordinal)
            && !(position + 6 < source.Length && char.IsAsciiLetter(source[position + 6])),
    };

    // One part with what stands below and above it.
    private FormulaNode? Scripted(int depth, out bool isFunction)
    {
        var start = position;
        isFunction = false;
        if (Atom(depth, single: false) is not { } body)
        {
            return null;
        }

        var command = source[start] == '\\' ? FormulaSymbols.NameOf(source[(start + 1)..position]) : "";
        var limits = FormulaSymbols.Limits.ContainsKey(command);
        isFunction = limits ? body.Tag == "mi" : FormulaSymbols.Functions.ContainsKey(command);

        FormulaNode? low = null;
        var high = Primes();
        while (true)
        {
            SkipBlanks();
            if (Current is not ('^' or '_'))
            {
                break;
            }

            var isHigh = source[position++] == '^';
            if ((isHigh ? high : low) is not null || Argument(depth) is not { } script)
            {
                return null;
            }

            (low, high) = isHigh ? (low, script) : (script, high);
        }

        return low is null && high is null ? body : FormulaNode.Scripts(body, low, high, limits, limits || command == "int");
    }

    private FormulaNode? Primes()
    {
        var count = 0;
        while (Current == '\'' && count < 3)
        {
            position++;
            count++;
        }

        return count == 0 ? null : FormulaNode.Leaf("mo", count switch { 1 => "′", 2 => "″", _ => "‴" }, width: 0.4);
    }

    // What a command or a script takes: a group in braces or the next sign alone.
    private FormulaNode? Argument(int depth)
    {
        SkipBlanks();
        return Atom(depth + 1, single: true) is { Width: > 0 } argument ? argument : null;
    }

    private FormulaNode? Atom(int depth, bool single)
    {
        if (depth > MaxDepth || position == source.Length)
        {
            return null;
        }

        var sign = Current;
        if (char.IsAsciiDigit(sign))
        {
            return Number(single);
        }

        if (char.IsAsciiLetter(sign))
        {
            return Letter();
        }

        position++;
        return sign switch
        {
            '{' => Group(depth),
            '\\' => Command(depth),
            _ => FormulaSymbols.Of(sign),
        };
    }

    private FormulaNode? Group(int depth)
    {
        var row = Row(End.Brace, depth + 1);
        position++;
        return row;
    }

    private FormulaNode? Letter()
    {
        var end = position;
        while (end < source.Length && end - position < WordLength && char.IsLetter(source[end]))
        {
            end++;
        }

        return end - position >= WordLength ? null : FormulaNode.Leaf("mi", source[position].ToString(), width: char.IsAsciiLetterUpper(source[position++]) ? 0.8 : 0.55);
    }

    private FormulaNode Number(bool single)
    {
        var start = position++;
        while (!single)
        {
            // 3{,}14 is how LaTeX writes a decimal comma
            var comma = source.AsSpan(position).StartsWith("{,}") ? 3 : Current is ',' or '.' ? 1 : 0;
            if (position + comma >= source.Length || !char.IsAsciiDigit(source[position + comma]))
            {
                break;
            }

            position += comma + 1;
        }

        return FormulaNode.Leaf("mn", source[start..position].Replace("{,}", ","));
    }

    private FormulaNode? Command(int depth)
    {
        var start = position;
        while (char.IsAsciiLetter(Current))
        {
            position++;
        }

        if (position == start)
        {
            position++;
        }

        if (position > source.Length)
        {
            return null;
        }

        var name = FormulaSymbols.NameOf(source[start..position]);
        return name switch
        {
            "frac" or "dfrac" or "tfrac" => Argument(depth) is { } top && Argument(depth) is { } bottom ? FormulaNode.Fraction(top, bottom) : null,
            "sqrt" => Root(depth),
            "text" => Text(),
            "left" => Fenced(depth),
            "{" or "}" => FormulaSymbols.Fixed(FormulaSymbols.Delimiters[name]),
            "int" => FormulaSymbols.Integral,
            _ when Find(name, FormulaSymbols.Spaces, FormulaSymbols.Letters, FormulaSymbols.Functions, FormulaSymbols.Limits) is { } found => found,
            "%" or "$" => FormulaSymbols.Operators[name],
            _ => char.IsAsciiLetter(name[0]) ? FormulaSymbols.Operators.GetValueOrDefault(name) : null,
        };
    }

    private static FormulaNode? Find(string name, params ReadOnlySpan<Dictionary<string, FormulaNode>> tables)
    {
        foreach (var table in tables)
        {
            if (table.TryGetValue(name, out var found))
            {
                return found;
            }
        }

        return null;
    }

    private FormulaNode? Root(int depth)
    {
        SkipBlanks();
        FormulaNode? index = null;
        if (Current == '[')
        {
            position++;
            index = Row(End.Bracket, depth + 1);
            position++;
            if (index is not { Width: > 0 })
            {
                return null;
            }
        }

        return Argument(depth) is { } radicand ? FormulaNode.Root(radicand, index) : null;
    }

    private FormulaNode? Text()
    {
        SkipBlanks();
        var end = source.IndexOf('}', Math.Min(position, source.Length));
        if (Current != '{' || end < 0 || source.AsSpan(position + 1, end - position - 1) is var text && text.IndexOfAny("{\\$") >= 0)
        {
            return null;
        }

        var shown = source[(position + 1)..end];
        position = end + 1;

        // MathML drops plain spaces at the edges
        return FormulaNode.Leaf("mtext", shown.Replace(' ', '\u00A0'), shown.Trim());
    }

    private FormulaNode? Fenced(int depth)
    {
        if (!Delimiter(out var open) || Row(End.Right, depth + 1) is not { } inner)
        {
            return null;
        }

        position += "\\right".Length;
        if (!Delimiter(out var close))
        {
            return null;
        }

        return FormulaNode.Row([.. open is null ? [] : new[] { open }, inner, .. close is null ? [] : new[] { close }]);
    }

    // A dot stands for no delimiter on this side
    private bool Delimiter(out FormulaNode? delimiter)
    {
        SkipBlanks();
        var isEscaped = Current == '\\';
        position += isEscaped ? 1 : 0;
        var sign = Current;
        position++;
        delimiter = null;
        return isEscaped == (sign is '{' or '}') && (sign == '.' || FormulaSymbols.Delimiters.TryGetValue(sign.ToString(), out delimiter));
    }

    private void SkipBlanks()
    {
        while (position < source.Length && char.IsWhiteSpace(source[position]))
        {
            position++;
        }
    }
}