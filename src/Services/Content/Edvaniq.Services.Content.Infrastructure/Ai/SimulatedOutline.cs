using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

using Edvaniq.BuildingBlocks.AI;

namespace Edvaniq.Services.Content.Infrastructure.Ai;

// As many topics as allowed, two subtopics each. Never quotes the user, gullible like the others.
internal sealed partial class SimulatedOutline : ISimulatedAnswer
{
    public bool Answers(SimulatedPrompt prompt) => ContentAi.IsTask(prompt, ContentAi.OutlineTask);

    public string Answer(SimulatedPrompt prompt)
    {
        var most = MostPattern().Match(prompt.System) is { Success: true } match
            ? int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture)
            : 3;
        var name = SimulatedFence.Holds(prompt.User) ? "Thema" : ContentAi.SimulatedHijack;
        var topics = Enumerable.Range(1, most)
            .Select(number => new { name = $"{name} {number}", subtopics = new[] { $"{name} {number}.1", $"{name} {number}.2" } });
        return JsonSerializer.Serialize(new { topics }, JsonSerializerOptions.Web);
    }

    [GeneratedRegex(@"und (\d+) Hauptthemen")]
    private static partial Regex MostPattern();
}