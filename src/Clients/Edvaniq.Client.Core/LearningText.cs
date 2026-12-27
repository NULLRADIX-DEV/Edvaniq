namespace Edvaniq.Client.Core;

// #1419: a text the AI wrote for a topic, as Content keeps it in a section
public static class LearningText
{
    private const string HeadingMark = "# ";
    private const string Break = "\n\n";

    // Only the section itself, without its neighbours and the name Content puts above it
    public static MarkdownText Of(SectionSource source)
    {
        var text = source.Text ?? "";
        var own = source is { Start: { } start, Length: { } length } ? text.Substring(start, length) : text;
        var end = own.IndexOf('\n');
        return own.StartsWith(HeadingMark, StringComparison.Ordinal) && end > 0 && own.AsSpan(end).StartsWith(Break)
            ? own[(end + Break.Length)..]
            : own;
    }
}