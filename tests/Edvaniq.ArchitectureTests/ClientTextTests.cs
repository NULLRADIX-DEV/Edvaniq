using Edvaniq.Client.Core;

namespace Edvaniq.ArchitectureTests;

// #359: a new text field can't reach a page before someone decided whether it is Markdown
public class ClientTextTests
{
    [Fact]
    public void EveryTextField_IsMarkdownText_OrKnownToBePlain() =>
        Rules.AssertNone(ClientTextRule.Violations(typeof(MarkdownText).Assembly), "The Markdown rule");

    [Fact]
    public void AnUnknownTextField_IsReported()
    {
        var found = ClientTextRule.Check([typeof(Card)], new HashSet<string> { "Card.Name", "Card.Gone" }).ToList();

        Assert.Equal(["Card.Back", "Card.Hints", "Card.Gone"], found.Select(line => line.Split(' ')[0]));
    }

    private sealed record Card(string Name, MarkdownText Front, string? Back, IReadOnlyList<string> Hints, int Box);
}