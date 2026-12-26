using Edvaniq.Client.Core;
using Edvaniq.Client.UI.Shell;

namespace Edvaniq.Client.UI.Pages;

// How well a topic is known as a color, the page says it in words too.
internal static class TopicTone
{
    public static ThreadTone Of(TopicProgress? progress) => progress?.State switch
    {
        TopicState.New => ThreadTone.Sky,
        TopicState.Weakness => ThreadTone.Ocher,
        TopicState.Secure => ThreadTone.Sage,
        _ => ThreadTone.Clay,
    };

    public static string ClassOf(TopicProgress? progress) => progress is null ? "tone" : ClassOf(Of(progress));

    public static string ClassOf(ThreadTone tone) => $"tone tone-{tone.ToString().ToLowerInvariant()}";

    // Null without topics. One that only holds others and has no standing of its own is left out.
    public static ThreadShape? CurveOf(IReadOnlyList<TopicInfo> topics, IReadOnlyDictionary<Guid, TopicProgress> standings, Guid? current)
    {
        var shown = topics
            .SelectMany(topic => topic.Subtopics.Select(subtopic => subtopic.Id)
                .Prepend(topic.Id)
                .Where(id => topic.Subtopics.Count == 0 || id != topic.Id || ValueOf(id) > 0))
            .ToList();
        if (shown.Count == 0)
        {
            return null;
        }

        var at = current is { } id ? Math.Max(0, shown.IndexOf(id)) : 0;
        return new ThreadShape(ThreadKind.Curve)
        {
            Values = [.. shown.Select(ValueOf)],
            Current = at,
            Tone = Of(standings.GetValueOrDefault(shown[at])),
        };

        // a new topic stands at a start value, that is nothing learned yet
        int ValueOf(Guid topic) => standings.GetValueOrDefault(topic) is { State: not TopicState.New } progress ? progress.Mastery : 0;
    }
}
