using Edvaniq.Client.Core;

namespace Edvaniq.Client.UI.Pages;

// The proposal as the user edits it. Content hears of it only with the confirmation.
public sealed class OutlineDraft
{
    private readonly IReadOnlyList<OutlineTopic> proposed;
    private IReadOnlyList<DraftTopic> topics;
    private IReadOnlyList<DraftTopic>? beforeRemove;
    private int lastKey;

    public OutlineDraft(IReadOnlyList<OutlineTopic> proposed, IReadOnlyList<OutlineTopic>? edited = null)
    {
        this.proposed = proposed;
        topics = [.. (edited ?? proposed).Select(topic => new DraftTopic(
            ++lastKey, topic.Name, [.. topic.Subtopics.Select(subtopic => new DraftSubtopic(++lastKey, subtopic))]))];
    }

    public IReadOnlyList<DraftTopic> Topics => topics;

    public bool Full => topics.Count >= OutlineValues.MaxTopics;

    // Only until the next change, or undoing could break a limit or double a name.
    public bool CanUndo => beforeRemove is not null;

    public bool Changed =>
        topics.Count != proposed.Count
        || topics.Zip(proposed).Any(pair =>
            pair.First.Name != pair.Second.Name || !pair.First.Subtopics.Select(subtopic => subtopic.Name).SequenceEqual(pair.Second.Subtopics));

    // Null when the name can be used. Content has the last word on names that only look alike.
    public string? CheckName(string name, int? own = null) =>
        name.Trim() is not { Length: > 0 } trimmed ? Feedback.FeedbackTexts.TopicEditing.NameEmpty
        : trimmed.Length > TopicValues.NameMaxLength ? Feedback.FeedbackTexts.Goal.TopicTooLong
        : Names().Any(entry => entry.Key != own && string.Equals(entry.Name.Trim(), trimmed, StringComparison.OrdinalIgnoreCase))
            ? Feedback.FeedbackTexts.Outline.NameTaken
        : null;

    public int Add(string name)
    {
        Change([.. topics, new DraftTopic(++lastKey, name.Trim(), [])]);
        return lastKey;
    }

    public int AddSubtopic(int topic, string name)
    {
        var added = new DraftSubtopic(++lastKey, name.Trim());
        Change([.. topics.Select(entry => entry.Key == topic ? entry with { Subtopics = [.. entry.Subtopics, added] } : entry)]);
        return added.Key;
    }

    public void Rename(int key, string name) =>
        Change([.. topics.Select(topic => topic.Key == key
            ? topic with { Name = name.Trim() }
            : topic with { Subtopics = [.. topic.Subtopics.Select(subtopic => subtopic.Key == key ? subtopic with { Name = name.Trim() } : subtopic)] })]);

    // A topic takes its subtopics along.
    public void Remove(int key)
    {
        var before = topics;
        Change([.. topics.Where(topic => topic.Key != key)
            .Select(topic => topic with { Subtopics = [.. topic.Subtopics.Where(subtopic => subtopic.Key != key)] })]);
        beforeRemove = before;
    }

    public void Undo()
    {
        if (beforeRemove is { } before)
        {
            Change(before);
        }
    }

    // Null for a position the outline doesn't have.
    public int? KeyAt(int topic, int? subtopic) =>
        topics.ElementAtOrDefault(topic) is not { } entry ? null
        : subtopic is not { } index ? entry.Key
        : entry.Subtopics.ElementAtOrDefault(index)?.Key;

    public IReadOnlyList<OutlineTopic> ToTopics() =>
        [.. topics.Select(topic => new OutlineTopic(topic.Name, [.. topic.Subtopics.Select(subtopic => subtopic.Name)]))];

    private IEnumerable<(int Key, string Name)> Names() =>
        topics.SelectMany(topic => topic.Subtopics.Select(subtopic => (subtopic.Key, subtopic.Name)).Prepend((topic.Key, topic.Name)));

    private void Change(IReadOnlyList<DraftTopic> changed)
    {
        topics = changed;
        beforeRemove = null;
    }
}

public sealed record DraftTopic(int Key, string Name, IReadOnlyList<DraftSubtopic> Subtopics)
{
    public bool Full => Subtopics.Count >= OutlineValues.MaxSubtopics;
}

public sealed record DraftSubtopic(int Key, string Name);