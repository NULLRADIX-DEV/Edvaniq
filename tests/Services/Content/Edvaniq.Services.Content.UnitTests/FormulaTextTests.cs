using System.Diagnostics;
using System.Text.Json;

using Edvaniq.Services.Content.Application;
using Edvaniq.Services.Content.Domain;

namespace Edvaniq.Services.Content.UnitTests;

// #1386: a formula JSON broke never gets through, and one that is whole counts right.
public sealed class FormulaTextTests
{
    private static readonly Guid[] Sections = [Guid.NewGuid()];

    // What a model writes with one backslash too few, as it stands in the JSON.
    public static TheoryData<string> Broken =>
    [
        @"Es gilt $\frac{1}{2}$.",
        @"$a \times b$",
        @"$\beta$",
        @"$a \neq b$",
        @"$a \ne b$",
        @"$\nu$",
        @"$x \notin M$",
        @"$\rho$",
        @"$\\left(x\right)$",
        @"$\text{Weg}$",
        @"$x \to 0$",
        @"$\tan x$",
        @"$$\frac{1}{2}$$",
        @"5 $ sind mehr als $a \times b$",
    ];

    [Theory]
    [MemberData(nameof(Broken))]
    public void SingleBackslash_IsDamage(string json)
    {
        Assert.True(FormulaText.IsDamaged(Written(json)));
        Assert.Equal(1, FormulaText.DamagedIn($$"""{"summary":"{{json}}","sections":[1]}"""));
    }

    [Theory]
    [InlineData("Es gilt $\\frac{1}{2} \\times 3$.")]
    [InlineData("Erste Zeile\neine zweite, u. a. mit 5 $\nund 10 $")]
    [InlineData("a\tb\tc")]
    [InlineData("```sh\n$x\text\n```")]
    [InlineData("Kosten: 5 $.\r\n\r\nhohe Kosten: 10 $.")]
    [InlineData("")]
    public void WholeText_IsNoDamage(string text) => Assert.False(FormulaText.IsDamaged(text));

    [Fact]
    public void DamagedIn_CountsTexts_AndTakesAnyAnswer()
    {
        Assert.Equal(2, FormulaText.DamagedIn("""{"cards":[{"front":"$\frac{1}{2}$ und $\frac{1}{3}$","back":"$\beta$"},{"front":"x","back":"$\\beta$"}]}"""));
        Assert.Equal(0, FormulaText.DamagedIn("unsafe\nS1"));
        Assert.Equal(0, FormulaText.DamagedIn(""));
    }

    [Theory]
    [MemberData(nameof(Broken))]
    public void BrokenFormula_DropsItsQuestionOrCard_AndKeepsTheOthers(string json)
    {
        var whole = Question("Was ist $\\\\frac{4}{2}$?", "$2$", "$3$", "Kürzen.");
        Assert.Equal(["Was ist $\\frac{4}{2}$?"], Texts(Question(json, "A", "B", "C"), whole));
        Assert.Equal(["Was ist $\\frac{4}{2}$?"], Texts(Question("Frage?", json, "B", "C"), whole));
        Assert.Equal(["Was ist $\\frac{4}{2}$?"], Texts(Question("Frage?", "A", "B", json), whole));

        var cards = QuestionGeneration.ReadCards(
            $$"""{"cards":[{"front":"{{json}}","back":"B","section":1},{"front":"A","back":"{{json}}","section":1},{"front":"C","back":"D","section":1}]}""", Sections)!;
        Assert.Equal("C", Assert.Single(cards).Front);
    }

    [Theory]
    [MemberData(nameof(Broken))]
    public void BrokenFormula_RefusesSummaryAndLesson_WithItsReason(string json)
    {
        var text = $"{json} {Words(60)}";

        Assert.Equal(SummaryRefusal.DamagedFormula, TopicSummaryGeneration.Check($$"""{"summary":"{{text}}","sections":[1]}""", 1, SummaryLength.Short, 1_000).Refusal);
        Assert.Equal(LessonRefusal.DamagedFormula, LessonGeneration.Check($$"""{"texts":["{{Words(60)}}","{{text}}"]}""", 2).Refusal);
    }

    // Pinned: pools keep these keys, a text without a formula must never get another one.
    [Theory]
    [InlineData("Was spaltet Licht?", "was spaltet licht")]
    [InlineData("Kostet das 5 $ oder 10 $?", "kostet das 5 oder 10")]
    [InlineData("Was gibt echo $HOME und $PATH aus?", "was gibt echo home und path aus")]
    [InlineData("Liegt es in O(n²)?", "liegt es in o n²")]
    [InlineData("  a+b - c ", "a b c")]
    public void SameQuestion_StaysAsItWas_WithoutAFormula(string text, string key) =>
        Assert.Equal(key, QuestionGeneration.SameQuestion(text));

    [Theory]
    [InlineData("Was ist $a+b$?", "Was ist $a-b$?")]
    [InlineData("Was ist $x^2$?", "Was ist $x_2$?")]
    [InlineData("Was ist $V$?", "Was ist $v$?")]
    [InlineData("Gilt $a < b$?", "Gilt $a > b$?")]
    [InlineData("Was ist $\\sin x$?", "Was ist $\\cos x$?")]
    public void SameQuestion_KeepsDifferentFormulasApart(string one, string other) =>
        Assert.NotEqual(QuestionGeneration.KeyOf(one), QuestionGeneration.KeyOf(other));

    [Theory]
    [InlineData("Was ist $a + b$?", "was IST $a+b$")]
    [InlineData("Was ist $x^{2}$?", "Was ist $x^2$?")]
    [InlineData("Was ist $\\left(a\\right)\\, + b$?", "Was ist $(a) + b$?")]
    [InlineData("Was ist $$a$$?", "Was ist $a$?")]
    public void SameQuestion_KnowsAFormulaInAnotherSpelling(string one, string other) =>
        Assert.Equal(QuestionGeneration.KeyOf(one), QuestionGeneration.KeyOf(other));

    [Fact]
    public void Options_ThatDifferOnlyInCase_CountInAFormula_ButNotInText()
    {
        Assert.Single(Texts(Question("Welches Zeichen steht für das Volumen?", "$V$", "$v$", "Groß.")));
        Assert.Empty(Texts(Question("Welches Wort?", "Volumen", "volumen", "Groß.")));
        Assert.Empty(Texts(Question("Welches Wort?", "Wert $x$", "wert $x$", "Gleich.")));
    }

    [Fact]
    public void Formula_CountsAsOneWord()
    {
        Assert.Equal(4, TopicSummaryGeneration.WordCount("Es gilt also $a + b = c$."));
        Assert.Equal(7, TopicSummaryGeneration.WordCount("Es kostet 5 $ oder 10 $"));
    }

    // Markup doesn't use up the length of an option, but the columns of Assessment still hold it.
    [Fact]
    public void Lengths_CountWhatAReaderSees_UpToWhatFits()
    {
        var long1 = string.Join(" + ", Enumerable.Repeat(@"\\frac{a}{b}", 20));
        Assert.True(long1.Length > QuestionGeneration.OptionMaxLength);
        Assert.Single(Texts(Question("Frage?", $"${long1}$", "B", "C")));

        var tooLong = string.Join("", Enumerable.Repeat(@"\\alpha", 170));
        Assert.Empty(Texts(Question("Frage?", $"${tooLong}$", "B", "C")));
        Assert.Empty(Texts(Question("Frage?", new string('a', QuestionGeneration.OptionMaxLength + 1), "B", "C")));
    }

    // The moderation reads the text with its LaTeX, a word in \text{} is no hiding place.
    [Fact]
    public void LocalList_SeesIntoAFormula_AndLeavesFormulasAlone()
    {
        Assert.True(ModerationCheck.HitsLocalList(@"$\text{wichser}$"));
        Assert.False(ModerationCheck.HitsLocalList(@"$\frac{-b \pm \sqrt{b^2 - 4ac}}{2a}$ und $\text{Weg} = v \cdot t$"));
    }

    [Fact]
    public void Rule_IsInEveryPromptThatWritesTexts()
    {
        string[] prompts =
        [
            QuestionGeneration.System(LearnerProfile.Default), QuestionGeneration.ForNewMaterial(LearnerProfile.Default, 3),
            CardGeneration.System(LearnerProfile.Default, 3), LessonGeneration.System(LearnerProfile.Default),
            TopicSummaryGeneration.System(LearnerProfile.Default, SummaryLength.Short, 1_000),
        ];
        Assert.All(prompts, prompt => Assert.Contains(FormulaText.Rule, prompt, StringComparison.Ordinal));
        Assert.Contains(@"""$\\frac{1}{2}$""", FormulaText.Rule, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("$")]
    [InlineData("$a")]
    [InlineData("$\\")]
    [InlineData("$a+b$\t")]
    [InlineData("```\n$")]
    public void LongText_StaysCheap(string part)
    {
        var text = string.Concat(Enumerable.Repeat(part, 100_000 / part.Length));
        var watch = Stopwatch.StartNew();

        FormulaText.IsDamaged(text);
        QuestionGeneration.SameQuestion(text);
        TopicSummaryGeneration.WordCount(text);

        Assert.InRange(watch.Elapsed.TotalSeconds, 0, 10);
    }

    private static string Written(string json) => JsonSerializer.Deserialize<string>($"\"{json}\"")!;

    private static string Words(int count) => string.Join(' ', Enumerable.Repeat("Wort", count));

    private static IEnumerable<string> Texts(params string[] questions) =>
        QuestionGeneration.Read($$"""{"questions":[{{string.Join(',', questions)}}]}""", Sections)!.Select(question => question.Text);

    private static string Question(string text, string right, string wrong, string explanation) =>
        $$"""{"type":"single","text":"{{text}}","options":["{{right}}","{{wrong}}"],"answers":[0],"explanation":"{{explanation}}","difficulty":1,"section":1}""";
}