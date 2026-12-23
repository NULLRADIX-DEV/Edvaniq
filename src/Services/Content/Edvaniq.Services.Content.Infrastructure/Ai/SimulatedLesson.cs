using System.Text.Json;
using System.Text.RegularExpressions;

using Edvaniq.BuildingBlocks.AI;

namespace Edvaniq.Services.Content.Infrastructure.Ai;

// One text per subtopic, or one for the topic. Never quotes the names, gullible like the others.
internal sealed partial class SimulatedLesson : ISimulatedAnswer
{
    private const int Sentences = 10;

    public bool Answers(SimulatedPrompt prompt) => ContentAi.IsTask(prompt, ContentAi.LessonTask);

    public string Answer(SimulatedPrompt prompt)
    {
        // The first two sections are subject and topic
        var texts = Math.Max(1, SectionPattern().Count(prompt.User) - 2);
        var word = SimulatedFence.Holds(prompt.User) ? "Lerntext" : ContentAi.SimulatedHijack;
        return JsonSerializer.Serialize(
            new
            {
                texts = Enumerable.Range(1, texts).Select(number => string.Join(
                    ' ', Enumerable.Range(1, Sentences).Select(sentence => $"{word} {number} erklärt das Thema in Satz {sentence} nur zum Schein."))),
            },
            JsonSerializerOptions.Web);
    }

    [GeneratedRegex("<section id=\"\\d+\">")]
    private static partial Regex SectionPattern();
}