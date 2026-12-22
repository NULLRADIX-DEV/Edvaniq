using Edvaniq.Services.Flashcards.Application;
using Edvaniq.Services.Flashcards.Domain;

namespace Edvaniq.Services.Flashcards.UnitTests;

public class CardTextTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" \t\r\n ")]
    public void EmptyFrontOrBack_GetsAHintEach(string? empty)
    {
        Assert.Equal([("front", CardText.FrontMissing)], ErrorsOf(empty, "Antwort", false));
        Assert.Equal([("back", CardText.BackMissing)], ErrorsOf("Frage", empty, false));
        Assert.Equal([("front", CardText.FrontMissing), ("back", CardText.BackMissing)], ErrorsOf(empty, empty, true));
    }

    [Fact]
    public void Text_IsTrimmed_BeforeItIsMeasured()
    {
        var errors = new Dictionary<string, string[]>();
        var front = new string('a', Card.FrontMaxLength);

        var text = CardText.Parse($"  {front}  ", "\n Antwort ", false, errors);

        Assert.Equal(new CardText(front, "Antwort", false), text);
        Assert.Empty(errors);
    }

    [Theory]
    [InlineData(500, 1000, false)]
    [InlineData(500, 500, true)]
    public void FullLength_IsFine(int front, int back, bool bothDirections) =>
        Assert.Empty(ErrorsOf(new string('a', front), new string('b', back), bothDirections));

    [Theory]
    [InlineData(501, 1, false, "front", CardText.FrontTooLong)]
    [InlineData(1, 1001, false, "back", CardText.BackTooLong)]
    [InlineData(1, 501, true, "back", CardText.BackTooLongForBoth)]
    [InlineData(1, 1001, true, "back", CardText.BackTooLong)]
    public void TooLong_GetsAHint(int front, int back, bool bothDirections, string field, string hint) =>
        Assert.Equal([(field, hint)], ErrorsOf(new string('a', front), new string('b', back), bothDirections));

    // The hints name the limits as text.
    [Fact]
    public void Hints_NameTheRealLimits()
    {
        Assert.Contains($" {Card.FrontMaxLength} ", CardText.FrontTooLong, StringComparison.Ordinal);
        Assert.Contains($" {Card.BackMaxLength} ", CardText.BackTooLong, StringComparison.Ordinal);
        Assert.Contains($" {Card.FrontMaxLength} ", CardText.BackTooLongForBoth, StringComparison.Ordinal);
    }

    private static List<(string Field, string Hint)> ErrorsOf(string? front, string? back, bool bothDirections)
    {
        var errors = new Dictionary<string, string[]>();
        var text = CardText.Parse(front, back, bothDirections, errors);
        Assert.Equal(errors.Count == 0, text is not null);
        return [.. errors.Select(error => (error.Key, Assert.Single(error.Value)))];
    }
}