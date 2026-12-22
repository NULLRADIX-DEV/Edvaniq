using System.Diagnostics;

using Bunit;

using Edvaniq.Client.Core;
using Edvaniq.Client.TestData;
using Edvaniq.Client.UI.Markdown;

namespace Edvaniq.Client.UnitTests;

// #353: colors for code, and never anything else than the code itself
public sealed class CodeHighlightTests
{
    private const string Search = "def suche(liste, wert):\n    links = 0  # Start\n    while links <= 10:\n        return \"gefunden\"";

    public static TheoryData<string> Languages => ["python", "csharp", "java", "javascript", "typescript", "sql", "C#", "PY"];

    [Theory]
    [InlineData("python", "x = \"\"\"a\nb\"\"\"  # c\nif x: 1.5", "\"\"\"a\nb\"\"\"", "# c", "if", "1.5")]
    [InlineData("csharp", "var p = @\"C:\\\"; // c\nreturn 0x1F;", "@|\"C:\\\"", "// c", "return", "0x1F")]
    [InlineData("java", "/* c\nd */ String s = \"a\\\"b\"; int i = 7;", "\"a\\\"b\"", "/* c\nd */", "int", "7")]
    [InlineData("javascript", "const t = `a\n'b`; // c\n1_000", "`a\n'b`", "// c", "const", "1_000")]
    [InlineData("typescript", "let s: string = 'a'; /* c */ 42", "'a'", "/* c */", "let", "42")]
    [InlineData("sql", "SELECT 3 FROM t WHERE n = 'it''s' -- c", "'it''s'", "-- c", "SELECT", "3")]
    public void Code_HasItsKinds(string language, string code, string text, string comment, string keyword, string number)
    {
        var pieces = CodeHighlight.Of(code, language);

        Assert.Contains(new CodePiece(CodeKind.Text, text[(text.IndexOf('|') + 1)..]), pieces);
        Assert.Contains(new CodePiece(CodeKind.Comment, comment), pieces);
        Assert.Contains(new CodePiece(CodeKind.Keyword, keyword), pieces);
        Assert.Contains(new CodePiece(CodeKind.Number, number), pieces);
        Assert.Equal(code, Joined(pieces));
    }

    [Theory]
    [MemberData(nameof(Languages))]
    public void Pieces_AlwaysAddUpToTheCode(string language)
    {
        string[] broken = ["\"offen", "'offen\nweiter", "\"\"\"offen", "/* offen", "`offen", "\"\\", "@\"", "$@\"a", "#", "--", "/", "1.", "1..2", "", "\n", "ä😀\"😀"];
        foreach (var code in (string[])[.. broken, .. HostileText.Payloads, .. HostileText.MarkdownPayloads, Search])
        {
            var pieces = CodeHighlight.Of(code, language);

            Assert.Equal(code, Joined(pieces));
            Assert.All(pieces.Zip(pieces.Skip(1)), pair => Assert.NotEqual(pair.First.Kind, pair.Second.Kind));
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("text")]
    [InlineData("\" onclick=\"alert(1)")]
    public void UnknownLanguage_StaysPlain(string? language) =>
        Assert.Equal([new CodePiece(CodeKind.Plain, Search)], CodeHighlight.Of(Search, language));

    [Fact]
    public void LongCode_StaysPlain()
    {
        var longest = new string('1', CodeHighlight.MaxLength);

        Assert.Equal(CodeKind.Number, Assert.Single(CodeHighlight.Of(longest, "python")).Kind);
        Assert.Equal(CodeKind.Plain, Assert.Single(CodeHighlight.Of(longest + "1", "python")).Kind);
    }

    // a scan that goes back over these would take minutes
    [Theory]
    [InlineData("\"")]
    [InlineData("\"\n")]
    [InlineData("'")]
    [InlineData("\"\"\"a")]
    [InlineData("@\"")]
    [InlineData("/*")]
    [InlineData("`\\")]
    [InlineData("a1 ")]
    public void OpenEnds_TakeNoTime(string piece)
    {
        var code = string.Concat(Enumerable.Repeat(piece, CodeHighlight.MaxLength / piece.Length));
        var watch = Stopwatch.StartNew();
        foreach (var language in Languages)
        {
            Assert.Equal(code, Joined(CodeHighlight.Of(code, language.Data)));
        }

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(2), $"{watch.Elapsed}");
    }

    [Fact]
    public void AMistakeInTheColors_LeavesTheCodePlain()
    {
        CodePiece[] plain = [new(CodeKind.Plain, Search)];

        Assert.Equal(plain, CodeHighlight.OrPlain(Search, () => throw new InvalidOperationException()));
        Assert.Equal(plain, CodeHighlight.OrPlain(Search, () => []));
        Assert.Equal(plain, CodeHighlight.OrPlain(Search, () => [new(CodeKind.Keyword, "def")]));
    }

    [Fact]
    public void Block_ShowsItsColors_AndTakesTheFocus()
    {
        var page = Render($"```python\n{Search}\n```");

        var block = page.Find("pre");
        Assert.Equal(("group", "Code", "0"), (block.GetAttribute("role"), block.GetAttribute("aria-label"), block.GetAttribute("tabindex")));
        Assert.Equal(Search, page.Find("pre > code").TextContent);
        Assert.Equal(["def", "while", "return"], page.FindAll(".code-keyword").Select(piece => piece.TextContent));
        Assert.Equal(["\"gefunden\""], page.FindAll(".code-text").Select(piece => piece.TextContent));
        Assert.Equal(["# Start"], page.FindAll(".code-comment").Select(piece => piece.TextContent));
        Assert.Equal(["0", "10"], page.FindAll(".code-number").Select(piece => piece.TextContent));
    }

    [Fact]
    public void Block_WithoutAKnownLanguage_HasNoColors()
    {
        var page = Render($"```\n{Search}\n```\n\n```\" onclick=\"alert(1)\n{Search}\n```\n\nund `def` im Satz");

        Assert.Equal([Search, Search], page.FindAll("pre > code").Select(code => code.TextContent));
        Assert.Empty(page.FindAll("span, [onclick]"));
    }

    [Fact]
    public void HostileCode_StaysText()
    {
        foreach (var payload in HostileText.Payloads)
        {
            var page = Render($"```js\n{payload}\n```");

            Assert.Equal(payload, page.Find("pre > code").TextContent);
            Assert.Empty(page.FindAll(HostileText.Injected));
        }
    }

    private static string Joined(IEnumerable<CodePiece> pieces) => string.Concat(pieces.Select(piece => piece.Text));

    private static IRenderedComponent<SafeMarkdown> Render(string text)
    {
        var context = new BunitContext();
        return context.Render<SafeMarkdown>(parameters => parameters.Add(p => p.Text, (MarkdownText)text));
    }
}