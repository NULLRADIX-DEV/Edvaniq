using Edvaniq.Client.UI.Markdown;
using Edvaniq.Services.Assessment.Domain;
using Edvaniq.Services.Content.Application;

namespace Edvaniq.ArchitectureTests;

// #1386: the clients can set what the prompts allow, and the other services can store it.
public class FormulaPromptTests
{
    private static readonly Dictionary<string, string> Used = new()
    {
        ["frac"] = @"\frac{1}{2}",
        ["sqrt"] = @"\sqrt{2}",
        ["sum"] = @"\sum_{k=1}^{n} k",
        ["int"] = @"\int_0^1 x",
        ["lim"] = @"\lim_{x \to 0} x",
        ["text"] = @"\text{Weg}",
    };

    public static TheoryData<string> Commands => [.. FormulaText.Commands];

    [Theory]
    [MemberData(nameof(Commands))]
    public void EveryCommandOfThePrompts_CanBeSet(string command)
    {
        var formula = Used.GetValueOrDefault(command, $@"a \{command} b");

        Assert.NotNull(FormulaReader.Read(formula));
        Assert.Equal([$"${formula}$"], FormulaText.Of($"Es gilt ${formula}$."));
    }

    [Fact]
    public void Lengths_FitAssessment()
    {
        Assert.True(QuestionGeneration.TextMaxLength <= Question.TextMaxLength);
        Assert.True(QuestionGeneration.OptionSourceMaxLength <= Question.OptionMaxLength);
        Assert.True(QuestionGeneration.ExplanationSourceMaxLength <= Question.ExplanationMaxLength);
    }
}