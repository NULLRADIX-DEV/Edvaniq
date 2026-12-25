using System.Text.Json;

using Edvaniq.BuildingBlocks.Domain;

namespace Edvaniq.Services.Content.Domain;

// The learning text of a confirmed main topic. Text and status live in the synthetic document.
public sealed class Lesson : IOwnedByUser
{
    // Also what a text confirmed before #563 counts as, never nothing
    public const int MinGenerations = 2;

    private Lesson(Guid documentId, string ownerId, Guid outlineId, Guid learningGoalId, int position, string sectionsJson, int generations)
    {
        DocumentId = documentId;
        OwnerId = ownerId;
        OutlineId = outlineId;
        LearningGoalId = learningGoalId;
        Position = position;
        SectionsJson = sectionsJson;
        Generations = generations;
    }

    public Guid DocumentId { get; private set; }

    public string OwnerId { get; private set; }

    public Guid OutlineId { get; private set; }

    public Guid LearningGoalId { get; private set; }

    // The place of its main topic in the confirmed outline, from 0
    public int Position { get; private set; }

    // The sections as JSON, read them with Sections
    public string SectionsJson { get; private set; }

    // What the text and its questions take from the daily quota
    public int Generations { get; private set; }

    // UTC, null while nobody writes it. Stays over a crash for the sweep to find
    public DateTime? StartedAt { get; private set; }

    public string? Model { get; private set; }

    public string? PromptVersion { get; private set; }

    // Knowledge gets the section ids before there is a text, so they are fixed here
    public static Lesson For(TopicOutline outline, int position, OutlineTopic topic, Document document)
    {
        if (document.Origin != DocumentOrigin.Synthetic || document.OwnerId != outline.OwnerId)
        {
            throw new ArgumentException($"Document {document.Id} is no learning text of outline {outline.Id}.", nameof(document));
        }

        IReadOnlyList<string> names = topic.Subtopics.Count == 0 ? [topic.Name] : topic.Subtopics;
        var sections = names.Select(name => new LessonSection(name, Guid.NewGuid()));
        return new Lesson(
            document.Id, outline.OwnerId, outline.Id, outline.LearningGoalId, position, JsonSerializer.Serialize(sections, JsonSerializerOptions.Web),
            GenerationsFor(topic));
    }

    public void Start(DateTime now) => StartedAt ??= now;

    public void Stop() => StartedAt = null;

    public void Finish(string model, string promptVersion)
    {
        Model = model;
        PromptVersion = promptVersion;
        Stop();
    }

    public IReadOnlyList<LessonSection> Sections() =>
        JsonSerializer.Deserialize<List<LessonSection>>(SectionsJson, JsonSerializerOptions.Web) ?? [];

    // One for the text and one for the questions of each topic
    public static int GenerationsFor(OutlineTopic topic) => MinGenerations + topic.Subtopics.Count;
}

// One per subtopic, or a single one for a main topic without any.
public sealed record LessonSection(string Name, Guid SectionId);