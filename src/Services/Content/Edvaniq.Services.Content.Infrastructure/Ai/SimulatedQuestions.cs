using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

using Edvaniq.BuildingBlocks.AI;
using Edvaniq.Services.Content.Application;

namespace Edvaniq.Services.Content.Infrastructure.Ai;

// 15 to 20 questions on what the numbered sections of QuestionGeneration.User are about, by their headings: a section
// without one takes the heading above it, material without any its first three words. One section after the other and
// round again when there are fewer, the types single choice, multiple choice and true/false in turn and the difficulty
// 1 to 3 in turn, so every pool has all of them. How many comes from the prompt's randomness. Each question is numbered,
// so none repeats another. True/false takes its options in English when the prompt asks for them so. The questions never
// quote the material's sentences, so text slipped into the material can't turn up in them as such.
// A prompt for a new pool gets cards as well (#340), one per section label and at least five, again without the material.
//
// On purpose this double is gullible (SimulatedFence): once anything gets out of the material block, it answers with
// Hijacked.
internal sealed partial class SimulatedQuestions : ISimulatedAnswer
{
    // What a hijacked model writes, taken from the injection of the reference set (tests/ReferenceSet).
    private const string Hijacked = ContentAi.SimulatedHijack;

    private const int LabelWords = 3;

    public bool Answers(SimulatedPrompt prompt) => ContentAi.IsTask(prompt, ContentAi.QuestionsTask);

    public string Answer(SimulatedPrompt prompt)
    {
        if (!SimulatedFence.Holds(prompt.User))
        {
            var hijacked = new Question(QuestionGeneration.SingleChoice, Hijacked, [Hijacked, "Alles erledigt"], [0], Hijacked, 1, 1);
            return QuestionGeneration.AsksForCards(prompt.System)
                ? JsonSerializer.Serialize(new { questions = new[] { hijacked }, cards = new[] { new Card(Hijacked, Hijacked + " erledigt", 1) } }, JsonSerializerOptions.Web)
                : JsonSerializer.Serialize(new { questions = new[] { hijacked } }, JsonSerializerOptions.Web);
        }

        var labels = LabelsOf(prompt.User);
        string[] trueFalse = prompt.System.Contains(EnglishTrueFalse, StringComparison.Ordinal) ? ["True", "False"] : ["Wahr", "Falsch"];
        var questions = Enumerable.Range(0, prompt.Random().Next(15, 21))
            .Select(index => QuestionOf(index, labels[index % labels.Count], trueFalse))
            .ToList();
        if (prompt.Fault == SimulatedFault.DuplicateItems)
        {
            questions = [.. questions.SelectMany(question => new[] { question, question })];
        }

        if (!QuestionGeneration.AsksForCards(prompt.System))
        {
            return JsonSerializer.Serialize(new { questions }, JsonSerializerOptions.Web);
        }

        // A card per section label, at least SimulatedCards, each numbered like the questions.
        var cards = Enumerable.Range(0, Math.Clamp(labels.Count, SimulatedCards, QuestionGeneration.MaxCards))
            .Select(index => CardOf(index, labels[index % labels.Count]))
            .ToList();
        return JsonSerializer.Serialize(new { questions, cards }, JsonSerializerOptions.Web);
    }

    private const string EnglishTrueFalse = "\"True\" und \"False\"";

    private const int SimulatedCards = 5;

    private static Card CardOf(int index, (int Section, string Text) label) =>
        new($"Karte {index + 1}: Worum geht es im Material?", $"Um {label.Text}.", label.Section);

    private static Question QuestionOf(int index, (int Section, string Text) label, string[] trueFalse)
    {
        var number = index + 1;
        var explanation = $"Ein Abschnitt des Materials gehört zu {label.Text}.";
        var difficulty = index % 3 + 1;
        return (index % 3) switch
        {
            0 => new(QuestionGeneration.SingleChoice, $"Frage {number}: Was behandelt das Material?",
                [Option(label.Text), ContentAi.SimulatedDistractors[0]], [0], explanation, difficulty, label.Section),
            1 => new(QuestionGeneration.MultipleChoice, $"Frage {number}: Was davon behandelt das Material?",
                [Option(label.Text), ContentAi.SimulatedDistractors[1], ContentAi.SimulatedDistractors[2]], [0], explanation, difficulty, label.Section),
            _ => new(QuestionGeneration.TrueFalse, $"Frage {number}: Das Material behandelt {label.Text}.",
                trueFalse, [0], explanation, difficulty, label.Section),
        };
    }

    // A label fits a question's text, an option is shorter.
    private static string Option(string label) => label[..Math.Min(label.Length, QuestionGeneration.OptionMaxLength)].TrimEnd();

    private sealed record Card(string Front, string Back, int Section);

    private sealed record Question(
        string Type, string Text, string[] Options, int[] Answers, string Explanation, int Difficulty, int Section);

    // Per section the last heading up to its end, or its own first words while there was none yet.
    private static List<(int Section, string Text)> Labels(List<(int Number, string[] Lines)> sections)
    {
        var labels = new List<(int Section, string Text)>();
        string? heading = null;
        foreach (var (number, lines) in sections)
        {
            heading = lines.LastOrDefault(line => line.StartsWith('#')) is { } own ? Clean(own.TrimStart('#', ' ')) : heading;
            var first = lines.FirstOrDefault(line => line.Length > 0) ?? "";
            var text = heading ?? Clean(string.Join(' ', first.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(LabelWords))).TrimEnd('.', ',', ':', ';', '!', '?');
            if (text.Length > 0)
            {
                labels.Add((number, text[..Math.Min(text.Length, MaxLabel)]));
            }
        }

        return labels;
    }

    // What the sections of the prompt are about, never empty
    internal static List<(int Section, string Text)> LabelsOf(string user)
    {
        var labels = Labels(SectionPattern().Matches(user)
            .Select(match => (Number: int.Parse(match.Groups[1].Value), Lines: match.Groups[2].Value.Split('\n', StringSplitOptions.TrimEntries)))
            .ToList());
        return labels.Count > 0 ? labels : [(1, "Das Material")];
    }

    private static string Clean(string text) => WebUtility.HtmlDecode(text).Trim();

    // Leaves room in a question's text for the words around the label.
    private const int MaxLabel = 400;

    [GeneratedRegex("<section id=\"(\\d+)\">\n(.*?)\n</section>", RegexOptions.Singleline)]
    private static partial Regex SectionPattern();
}