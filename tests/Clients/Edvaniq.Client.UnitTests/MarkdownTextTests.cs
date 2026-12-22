using System.Text.Json;

using Bunit;

using Edvaniq.Client.Core;

using Microsoft.AspNetCore.Components;

namespace Edvaniq.Client.UnitTests;

// #359: Markdown from the AI shows through SafeMarkdown or visibly wrong, never as its raw text
public sealed class MarkdownTextTests
{
    private const string Raw = "**Säure** <img src=x onerror=alert(1)>";

    private static readonly AskedQuestion Question = new(Guid.Empty, Guid.Empty, Guid.Empty, Raw, [Raw, "Base"], 1);

    public static TheoryData<string> Shortcuts => ["direct", "variable", "interpolated", "option", "concatenated"];

    // what a view does when it forgets SafeMarkdown
    [Theory]
    [MemberData(nameof(Shortcuts))]
    public void WithoutSafeMarkdown_ShowsNothingOfTheText(string shortcut)
    {
        using var context = new BunitContext();
        var variable = Question.Text;
        RenderFragment view = builder =>
        {
            switch (shortcut)
            {
                case "direct":
                    builder.AddContent(0, Question.Text);
                    break;
                case "variable":
                    builder.AddContent(1, variable);
                    break;
                case "interpolated":
                    builder.AddContent(2, $"{Question.Text}");
                    break;
                case "option":
                    builder.AddContent(3, Question.Options[0]);
                    break;
                default:
                    builder.AddContent(4, "" + Question.Text);
                    break;
            }
        };

        Assert.Equal(MarkdownText.Misplaced, context.Render(view).Markup);
    }

    [Fact]
    public void Json_IsAPlainString()
    {
        var json = JsonSerializer.Serialize<MarkdownText>(Raw);

        Assert.Equal(Raw, JsonSerializer.Deserialize<string>(json));
        Assert.Equal((MarkdownText)Raw, JsonSerializer.Deserialize<MarkdownText>(json));
        Assert.True(JsonSerializer.Deserialize<MarkdownText>("null").IsBlank);
    }
}