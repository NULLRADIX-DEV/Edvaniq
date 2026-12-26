using Markdig;
using Markdig.Helpers;
using Markdig.Parsers;
using Markdig.Parsers.Inlines;
using Markdig.Renderers;
using Markdig.Syntax.Inlines;

namespace Edvaniq.Client.UI.Markdown;

// A formula the reader knows in full, IsBlock for one on a line of its own.
internal sealed class FormulaInline(FormulaNode root, string source, bool isBlock) : LeafInline
{
    public FormulaNode Root => root;

    public string Source => source;

    public bool IsBlock => isBlock;
}

internal sealed class FormulaExtension : IMarkdownExtension
{
    // Before the escapes, they would eat the backslash of \( and \[
    public void Setup(MarkdownPipelineBuilder pipeline) => pipeline.InlineParsers.InsertBefore<EscapeInlineParser>(new FormulaInlineParser());

    public void Setup(MarkdownPipeline pipeline, IMarkdownRenderer renderer)
    {
    }
}

// Finds $…$, $$…$$, \(…\) and \[…\].
internal sealed class FormulaInlineParser : InlineParser
{
    public FormulaInlineParser() => OpeningCharacters = ['$', '\\'];

    public override bool Match(InlineProcessor processor, ref StringSlice slice)
    {
        var (open, close) = (slice.CurrentChar, slice.PeekChar()) switch
        {
            ('$', '$') => ("$$", "$$"),
            ('$', _) => ("$", "$"),
            ('\\', '(') => ("\\(", "\\)"),
            ('\\', '[') => ("\\[", "\\]"),
            _ => ("", ""),
        };
        if (open.Length == 0 || Close(slice, open.Length, close) is not { } end)
        {
            return false;
        }

        var text = slice.Text[(slice.Start + open.Length)..end];
        if (open == "$" && !IsFormula(text, slice.PeekCharExtra(-1), slice.PeekCharAbsolute(end + 1)))
        {
            return false;
        }

        var source = slice.Text[slice.Start..(end + close.Length)];
        var root = FormulaReader.Read(text);
        if (root is null && open == "$" && !text.Contains('\\'))
        {
            return false;
        }

        var start = processor.GetSourcePosition(slice.Start, out var line, out var column);
        Inline inline = root is null ? new LiteralInline(source) : new FormulaInline(root, source, open is "$$" or "\\[");
        inline.Span = new(start, processor.GetSourcePosition(end + close.Length - 1));
        inline.Line = line;
        inline.Column = column;
        processor.Inline = inline;
        slice.Start = end + close.Length;
        return true;
    }

    // Looks no further than a formula may be long, keeps a text full of dollar signs cheap.
    private static int? Close(StringSlice slice, int skip, string close)
    {
        var last = Math.Min(slice.End, slice.Start + skip + FormulaReader.MaxLength);
        for (var index = slice.Start + skip; index + close.Length - 1 <= last; index++)
        {
            if (string.CompareOrdinal(slice.Text, index, close, 0, close.Length) == 0)
            {
                return index;
            }

            if (slice.Text[index] == '\\')
            {
                index++;
            }
        }

        return null;
    }

    // 5 $ und 10 $, 5$-10$ and $5-$10 are prices
    private static bool IsFormula(string text, char before, char after) =>
        text.Length > 0 && !char.IsWhiteSpace(text[0]) && !char.IsWhiteSpace(text[^1])
        && !char.IsLetterOrDigit(before) && !char.IsLetterOrDigit(after);
}