using System.Diagnostics;

using Bunit;

using Edvaniq.Client.TestData;
using Edvaniq.Client.UI.Markdown;

using Microsoft.AspNetCore.Components;

namespace Edvaniq.Client.UnitTests;

// #354: formulas in text from the AI are set as MathML, the rest stays text.
public sealed class FormulaTests : BunitContext
{
    public FormulaTests() => JSInterop.SetupModule(FormulaView.Module);

    public static TheoryData<string> Unreadable =>
    [
        "", " ", "{}", "\\", "\\foo", "\\sqrt", "\\sqrt{", "\\sqrt[3", "\\sqrt[]{2}", "\\frac{1}", "\\frac{1}{}", "{x", "x}", "^2", "x^", "x^2^3", "x_1_2",
        "\\left(x", "\\left(x\\right", "x\\right)", "\\left", "\\text", "\\text{a", "\\text{a{b}}", "a & b", "#", "x~y", "\\begin{matrix}a\\end{matrix}",
        "\\href{javascript:alert(1)}{x}", "\\def\\a{\\a}\\a", "5 und 10", "<script>", "\u0000", "\uD835", "😀",
        new string('x', FormulaReader.MaxLength + 1), string.Concat(Enumerable.Repeat("{", 400)),
        string.Concat(Enumerable.Repeat("\\sqrt", 90)) + "2", string.Concat(Enumerable.Repeat("\\left(", 60)), string.Concat(Enumerable.Repeat("x^{", 100)),
    ];

    [Theory]
    [InlineData("\\frac{1}{2}", "mfrac(1 2)")]
    [InlineData("\\sqrt{x}", "msqrt(x)")]
    [InlineData("\\sqrt[3]{x}", "mroot(x 3)")]
    [InlineData("x^2", "msup(x 2)")]
    [InlineData("x^23", "mrow(msup(x 2) 3)")]
    [InlineData("x_{ij}^2", "msubsup(x mrow(i j) 2)")]
    [InlineData("x^2_1", "msubsup(x 1 2)")]
    [InlineData("f'(x)", "mrow(msup(f ′) ( x ))")]
    [InlineData("E = mc^2", "mrow(E = m msup(c 2))")]
    [InlineData("\\alpha + \\Omega", "mrow(α + Ω)")]
    [InlineData("\\sum_{k=1}^{n} k", "mrow(munderover(∑ mrow(k = 1) n) k)")]
    [InlineData("\\int_0^1 x\\,dx", "mrow(msubsup(∫ 0 1) x mspace d x)")]
    [InlineData("\\lim_{n \\to \\infty} a_n", "mrow(munder(lim mrow(n → ∞)) mspace msub(a n))")]
    [InlineData("\\sin x", "mrow(sin mspace x)")]
    [InlineData("\\sin(x)", "mrow(sin ( x ))")]
    [InlineData("\\left(\\frac{a}{b}\\right)", "mrow(( mfrac(a b) ))")]
    [InlineData("\\left.x\\right|", "mrow(x |)")]
    [InlineData("a \\leq b \\rightarrow c", "mrow(a ≤ b → c)")]
    [InlineData("a ≤ π·r²", null)]
    [InlineData("a ≤ π·r", "mrow(a ≤ π · r)")]
    [InlineData("3,14 + 3{,}14 + 1.5", "mrow(3,14 + 3,14 + 1.5)")]
    [InlineData("\\{1, 2\\}", "mrow({ 1 , 2 })")]
    [InlineData("v = 5\\ \\text{m pro s}", "mrow(v = 5 mspace m\u00A0pro\u00A0s)")]
    [InlineData("90^\\circ", "msup(90 ∘)")]
    [InlineData("100\\,\\%", "mrow(100 mspace %)")]
    public void Formula_IsRead(string source, string? tree) =>
        Assert.Equal(tree, FormulaReader.Read(source) is { } root ? Tree(root) : null);

    [Theory]
    [MemberData(nameof(Unreadable))]
    public void Unreadable_IsNoFormula(string source) => Assert.Null(FormulaReader.Read(source));

    // Any cut and any mix of signs gives a formula or null, never an exception.
    [Fact]
    public void Reader_NeverThrows()
    {
        const string formula = "\\left(\\frac{a_1^{2}}{\\sqrt[3]{x'}}\\right)=\\sum_{k=1}^{n}\\text{ab c}3{,}1\\,\\%";
        for (var start = 0; start < formula.Length; start++)
        {
            for (var end = start; end <= formula.Length; end++)
            {
                _ = FormulaReader.Read(formula[start..end])?.ToJson();
            }
        }

        string[] parts = ["\\", "{", "}", "[", "]", "^", "_", "'", "\\left", "\\right", "\\sqrt", "\\frac", "\\text", "(", ".", ",", "1", "x", " ", "\\sum", "$"];
        var random = new Random(354);
        for (var round = 0; round < 20_000; round++)
        {
            _ = FormulaReader.Read(string.Concat(random.GetItems(parts, 12)))?.ToJson();
        }
    }

    // A name in flat text must not turn 1/2 into 12.
    [Theory]
    [InlineData("\\frac{1}{2}", "Bruch: 1 durch 2")]
    [InlineData("\\frac{a+b}{2}", "Bruch: a plus b durch 2, Ende Bruch")]
    [InlineData("x^2 \\ge 0", "x hoch 2 größer oder gleich 0")]
    [InlineData("\\sqrt[3]{8}", "3. Wurzel aus 8")]
    [InlineData("\\sum_{k=1}^n k", "Summe von k gleich 1 bis n, k")]
    [InlineData("\\lim_{n \\to \\infty} a_n", "Grenzwert für n gegen unendlich a Index n")]
    [InlineData("90^\\circ", "90 Grad")]
    public void Formula_ReadsAloud(string source, string spoken) => Assert.Equal(spoken, FormulaReader.Read(source)!.Spoken);

    [Theory]
    [InlineData("Es gilt $x^2$.", "$x^2$", "inline")]
    [InlineData("Es gilt \\(x^2\\).", "\\(x^2\\)", "inline")]
    [InlineData("$$x^2$$", "$$x^2$$", "block")]
    [InlineData("\\[\nx^2\n\\]", "\\[\nx^2\n\\]", "block")]
    [InlineData("- eins $a_1 * b_2 * c$", "$a_1 * b_2 * c$", "inline")]
    [InlineData("| a |\n|---|\n| $|x|$ |", "$|x|$", "inline")]
    [InlineData("**Satz: $x$**", "$x$", "inline")]
    public void Markdown_FindsFormulas(string text, string source, string display)
    {
        var formula = Show(text).Find("math-formula");

        Assert.Equal(source, formula.TextContent);
        Assert.Equal(display, formula.GetAttribute("data-display"));
        Assert.StartsWith("[\"", formula.GetAttribute("data-formula"));
        Assert.False(formula.HasAttribute("aria-label"));
    }

    [Theory]
    [InlineData("Das kostet 5 $ und 10 $.")]
    [InlineData("Das kostet 5$ und 10$.")]
    [InlineData("Zwischen 5$-10$ und $5-$10.")]
    [InlineData("Von US$5 bis US$6.")]
    [InlineData("Ein $ allein.")]
    [InlineData("Unbekannt: $\\foo_a_b$ und \\(\\foo\\) und \\[x^\\] und $$\\frac{1}$$.")]
    [InlineData("Offen: $x^2")]
    public void Markdown_KeepsOtherTextAsWritten(string text)
    {
        foreach (var inline in new[] { true, false })
        {
            var page = Show(text, inline);

            Assert.Empty(page.FindAll("math-formula"));
            Assert.Equal(text, string.Concat(page.Nodes.Select(node => node.TextContent)));
        }
    }

    [Fact]
    public void Price_KeepsTheMarkdownAroundIt() =>
        Assert.Equal("viel", Show("Erst 5$, dann **viel** mehr als 10$.").Find("strong").TextContent);

    [Fact]
    public void Code_HoldsNoFormula() => Assert.Empty(Show("`$x$`\n\n```\n$x$\n```").FindAll("math-formula"));

    [Fact]
    public void WideFormula_ScrollsInText_AndStaysSourceInALabel()
    {
        var wide = "$" + string.Join(" + ", Enumerable.Range(1, 30).Select(power => $"x^{{{power}}}")) + "$";

        var block = Show(wide).Find(".formula-block");
        Assert.Equal("0", block.GetAttribute("tabindex"));
        Assert.Equal("Formel", block.GetAttribute("aria-label"));

        var label = Show(wide, inline: true);
        Assert.Empty(label.FindAll("math-formula, [tabindex]"));
        Assert.Equal(wide, string.Concat(label.Nodes.Select(node => node.TextContent)));
    }

    [Fact]
    public void LabelFormula_HasASpokenName_AndNoTabStop()
    {
        var page = Show("$$\\frac{1}{2}$$", inline: true);

        Assert.Equal("Bruch: 1 durch 2", page.Find("math-formula[role=math]").GetAttribute("aria-label"));
        Assert.Equal("inline", page.Find("math-formula").GetAttribute("data-display"));
        Assert.Empty(page.FindAll("[tabindex]"));
    }

    // The script loads only for a page with a formula.
    [Fact]
    public void Script_LoadsOnlyForAFormula()
    {
        Show("Text ohne Formel, 5 $.");
        Assert.Empty(JSInterop.Invocations["import"]);

        Show("$x$");
        Assert.Single(JSInterop.Invocations["import"]);
    }

    [Fact]
    public void HostileText_StaysTextNextToAndInAFormula()
    {
        foreach (var hostile in HostileText.Payloads.Concat(HostileText.MarkdownPayloads))
        {
            foreach (var text in new[] { $"$x$ {hostile}", $"${hostile}$", $"\\({hostile}\\)", $"$\\text{{{hostile}}}$" })
            {
                var page = Show(text);
                Assert.Empty(page.FindAll(HostileText.Injected));
                Assert.All(page.FindAll("math-formula"), formula => Assert.Equal(
                    ["data-formula", "data-display"], formula.Attributes.Select(attribute => attribute.Name)));
            }
        }
    }

    // A long text of nothing but openers stays cheap.
    [Theory]
    [InlineData("$x")]
    [InlineData("\\(")]
    [InlineData("$$ ")]
    [InlineData("$\\sqrt{")]
    public void ManyOpeners_StayCheap(string opener)
    {
        var text = string.Concat(Enumerable.Repeat(opener, 20_000));
        var watch = Stopwatch.StartNew();

        SafeMarkdown.Parse(text);

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), $"took {watch.Elapsed}");
    }

    private IRenderedComponent<IComponent> Show(string text, bool inline = false) =>
        Render(builder =>
        {
            builder.OpenComponent<SafeMarkdown>(0);
            builder.AddComponentParameter(1, nameof(SafeMarkdown.Text), (Core.MarkdownText)text);
            builder.AddComponentParameter(2, nameof(SafeMarkdown.Inline), inline);
            builder.CloseComponent();
        });

    private static string Tree(FormulaNode node) => node switch
    {
        { Text: { } text } => text,
        { Children.Count: 0 } => node.Tag,
        _ => $"{node.Tag}({string.Join(' ', node.Children.Select(Tree))})",
    };
}