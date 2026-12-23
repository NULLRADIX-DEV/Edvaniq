using Edvaniq.Services.Content.Domain;

namespace Edvaniq.Services.Content.Application;

// Checks the outline a user confirms. Every message goes with the path of its name.
public static class OutlineConfirmation
{
    public const string TooManyTopicsCode = "tooManyTopics";

    public const string TooManySubtopicsCode = "tooManySubtopics";

    public const string NoTopics = "Das Themengerüst braucht mindestens ein Thema.";

    public const string TopicMissing = "Dieses Thema fehlt.";

    public const string BadName = "Gib einen Namen mit höchstens 80 Zeichen ein.";

    public const string DuplicateName = "Diesen Namen gibt es im Themengerüst schon.";

    public const string InappropriateName = "Dieser Name eignet sich hier nicht. Wähle einen anderen.";

    public static readonly string TooManyTopics = $"Ein Themengerüst hat höchstens {TopicOutlineGeneration.MaxTopics} Themen.";

    public static readonly string TooManySubtopics = $"Ein Thema hat höchstens {TopicOutlineGeneration.MaxSubtopics} Unterthemen.";

    public static OutlineConfirmationCheck Check(IReadOnlyList<ConfirmedTopic?>? topics)
    {
        if (topics is not { Count: > 0 })
        {
            return OutlineConfirmationCheck.Refused("topics", NoTopics);
        }

        if (topics.Count > TopicOutlineGeneration.MaxTopics)
        {
            return OutlineConfirmationCheck.Refused("topics", TooManyTopics, TooManyTopicsCode);
        }

        var errors = new Dictionary<string, string[]>();
        string? code = null;
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var clean = new List<OutlineTopic>();
        for (var index = 0; index < topics.Count; index++)
        {
            var path = $"topics[{index}]";
            if (topics[index] is not { } topic)
            {
                errors[path] = [TopicMissing];
                continue;
            }

            var name = NameAt($"{path}.name", topic.Name);
            var subtopics = topic.Subtopics ?? [];
            if (subtopics.Count > TopicOutlineGeneration.MaxSubtopics)
            {
                errors[$"{path}.subtopics"] = [TooManySubtopics];
                code = TooManySubtopicsCode;
                continue;
            }

            clean.Add(new(name, [.. subtopics.Select((subtopic, position) => NameAt($"{path}.subtopics[{position}]", subtopic))]));
        }

        return new(errors.Count == 0 ? clean : null, errors, code);

        // Same rule as for the AI, so its own outline always passes, even with C# next to C++
        string NameAt(string path, string? value)
        {
            var name = string.Join(' ', string.Concat((value ?? "").Select(c => char.IsControl(c) ? ' ' : c)).Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            var error = name.Length is 0 or > TopicOutlineGeneration.NameMaxLength ? BadName
                : ModerationCheck.HitsLocalList(name) ? InappropriateName
                : !names.Add(name) ? DuplicateName
                : null;
            if (error is not null)
            {
                errors[path] = [error];
            }

            return name;
        }
    }
}

public sealed record ConfirmedTopic(string? Name, IReadOnlyList<string?>? Subtopics);

// Topics is null when there are errors.
public sealed record OutlineConfirmationCheck(
    IReadOnlyList<OutlineTopic>? Topics, IReadOnlyDictionary<string, string[]> Errors, string? Code)
{
    internal static OutlineConfirmationCheck Refused(string path, string message, string? code = null) =>
        new(null, new Dictionary<string, string[]> { [path] = [message] }, code);
}