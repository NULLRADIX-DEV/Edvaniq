using Edvaniq.Client.Core;
using Edvaniq.Client.UI.Markdown;

namespace Edvaniq.Client.UnitTests;

// #1403: the question of a card as the flat text its buttons are named after
public sealed class CardNameTests
{
    [Theory]
    [InlineData("Was **entsteht** bei der `Photosynthese`?", "Was entsteht bei der Photosynthese?")]
    [InlineData("# Zelle\n\nWelche Teile hat sie?\n\n- Kern\n- Wand", "Zelle Welche Teile hat sie? Kern Wand")]
    [InlineData("Was gibt das aus?\n\n```csharp\nvar x = 1;\n```", "Was gibt das aus? var x = 1;")]
    [InlineData("Siehe [das Skript](https://example.org) &amp; ![Skizze](https://example.org/a.png)", "Siehe das Skript & Skizze")]
    [InlineData("Was ist <b>fett</b>?", "Was ist <b>fett</b>?")]
    public void Markdown_IsReadWithoutItsMarks(string question, string name) =>
        Assert.Equal(name, CardName.Of(CardText.Markdown(question)));

    [Fact]
    public void OwnText_StaysAsWritten() => Assert.Equal("Was heißt **?", CardName.Of(CardText.Own("Was  heißt\n**?")));

    [Fact]
    public void Lines_AreReadOneAfterTheOther() => Assert.Equal("Kern Wand", CardName.Of(CardText.Answers("Kern\nWand")));

    // Markdig refuses text nested this deep
    [Fact]
    public void UnreadableMarkdown_StaysAsWritten()
    {
        var text = new string('>', 5000) + "Tief";

        Assert.EndsWith("Tief", CardName.Of(CardText.Markdown(text)));
    }

    [Fact]
    public void Formula_IsSpoken()
    {
        var spoken = FormulaReader.Read("\\frac{a}{b}")!.Spoken;

        Assert.Equal($"Was ist {spoken}?", CardName.Of(CardText.Markdown("Was ist $\\frac{a}{b}$?")));
    }

    [Fact]
    public void LongQuestion_EndsAtAWord()
    {
        var name = CardName.Of(CardText.Own(string.Join(' ', Enumerable.Repeat("Mitochondrium", 20))));

        Assert.Equal("Mitochondrium Mitochondrium Mitochondrium Mitochondrium Mitochondrium …", name);
        Assert.InRange(name.Length, 1, CardName.MaxLength + 2);
    }

    // Cut inside, a formula would say something else
    [Fact]
    public void LongQuestion_KeepsAFormulaWholeOrLeavesItOut()
    {
        var spoken = FormulaReader.Read("\\frac{a}{b}")!.Spoken;
        var start = new string('x', CardName.MaxLength - 5);

        Assert.Equal($"{start} …", CardName.Of(CardText.Markdown($"{start} $\\frac{{a}}{{b}}$ und mehr")));
        Assert.Equal($"{spoken} …", CardName.Of(CardText.Markdown("$\\frac{a}{b}$ " + new string('x', CardName.MaxLength))));
    }

    [Fact]
    public void OneLongWord_StaysWhole()
    {
        var word = new string('x', CardName.MaxLength * 2);

        Assert.Equal(word, CardName.Of(CardText.Own(word)));
        Assert.Equal($"{word} …", CardName.Of(CardText.Own($"{word} und mehr")));
    }
}