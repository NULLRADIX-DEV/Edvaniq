using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

using Edvaniq.BuildingBlocks.AI;
using Edvaniq.Services.Content.Application;

namespace Edvaniq.Services.Content.Infrastructure.Ai;

// Numbers go on after the known cards, after MostCards the material is used up
// Gullible on purpose like the other doubles
internal sealed partial class SimulatedCards : ISimulatedAnswer
{
    public const int PerRound = 5;

    public const int MostCards = 30;

    public bool Answers(SimulatedPrompt prompt) => ContentAi.IsTask(prompt, ContentAi.CardsTask);

    public string Answer(SimulatedPrompt prompt)
    {
        if (!SimulatedFence.Holds(prompt.User))
        {
            return Json([new Card(ContentAi.SimulatedHijack, ContentAi.SimulatedHijack + " erledigt", 1)]);
        }

        var labels = SimulatedQuestions.LabelsOf(prompt.User);
        var last = KnownNumber().Matches(prompt.User)
            .Select(match => int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture))
            .DefaultIfEmpty(0).Max();
        var cards = Enumerable.Range(last, Math.Clamp(MostCards - last, 0, PerRound))
            .Select(index => new Card(
                $"Karte {index + 1}: Worum geht es im Material?", $"Um {labels[index % labels.Count].Text}.", labels[index % labels.Count].Section))
            .ToList();
        return Json(prompt.Fault == SimulatedFault.DuplicateItems ? [.. cards, .. cards] : cards);
    }

    private static string Json(IReadOnlyList<Card> cards) => JsonSerializer.Serialize(new { cards }, JsonSerializerOptions.Web);

    private sealed record Card(string Front, string Back, int Section);

    [GeneratedRegex(@"^Karte (\d{1,4}):", RegexOptions.Multiline)]
    private static partial Regex KnownNumber();
}