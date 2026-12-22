namespace Edvaniq.ArchitectureTests;

// The plain text rule in docs/architecture.md ("Clients"): text from the user or the AI is never written as markup.
public class ClientMarkupTests
{
    [Fact]
    public void Clients_NeverWriteAStringAsMarkup() =>
        Rules.AssertNone(ClientMarkupRule.Violations(Repository.Root), "The plain text rule");

    [Fact]
    public void Markup_IsReported()
    {
        string[] lines =
        [
            "<p>@topic.Name</p>",
            "<p>@((MarkupString)topic.Name)</p>",
            "builder.AddMarkupContent(0, text);",
            "element.innerHTML = text; document.write(text);",
            "<iframe srcdoc=\"@text\"></iframe>",
            "eval(text); new Function(text); evaluate(text);",
            "element.setHTMLUnsafe(text); range.createContextualFragment(text); new DOMParser();",
            "<p>@question.Text.RawMarkdown</p>",
            "<SafeMarkdown Text=\"@question.Text\" Inline />",
        ];

        Assert.Equal(
            [
                "Pages/View.razor:2 uses MarkupString",
                "Pages/View.razor:3 uses AddMarkupContent",
                "Pages/View.razor:4 uses innerHTML",
                "Pages/View.razor:4 uses document.write",
                "Pages/View.razor:5 uses srcdoc",
                "Pages/View.razor:6 uses eval",
                "Pages/View.razor:6 uses new Function",
                "Pages/View.razor:7 uses setHTMLUnsafe",
                "Pages/View.razor:7 uses createContextualFragment",
                "Pages/View.razor:7 uses DOMParser",
                "Pages/View.razor:8 uses RawMarkdown",
            ],
            ClientMarkupRule.Check("Pages/View.razor", lines));
    }
}