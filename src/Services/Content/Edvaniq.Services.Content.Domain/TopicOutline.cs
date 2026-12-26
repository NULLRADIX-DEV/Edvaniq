using System.Text.Json;

using Edvaniq.BuildingBlocks.Domain;
using Edvaniq.SharedKernel;

namespace Edvaniq.Services.Content.Domain;

// Topics for a goal before any material, from subject, goal and time alone. Two levels.
public sealed class TopicOutline : IOwnedByUser
{
    public const int SubjectMaxLength = 80;

    public const int GoalMaxLength = 200;

    public const int MaxWeeks = 52;

    // A direct one asks for no time
    public const int DirectWeeks = 2;

    public const string Unusable = "Die KI hat kein brauchbares Themengerüst geliefert. Versuch es noch einmal.";

    public const string RequestInappropriate = "Dieses Thema eignet sich hier nicht zum Lernen. Gib ein anderes Fach oder Ziel an.";

    public const string TopicsInappropriate =
        "Das Themengerüst eignet sich nicht zum Lernen und wurde nicht gespeichert. Versuch es mit einem anderen Fach oder Ziel.";

    private TopicOutline(
        string ownerId, Guid learningGoalId, string subject, string? goal, int weeks, bool usesTestDouble, bool direct, DateTime createdAt)
    {
        OwnerId = ownerId;
        LearningGoalId = learningGoalId;
        Subject = subject;
        Goal = goal;
        Weeks = weeks;
        UsesTestDouble = usesTestDouble;
        Direct = direct;
        CreatedAt = createdAt;
    }

    public Guid Id { get; private set; } = Guid.NewGuid();

    public string OwnerId { get; private set; }

    // Planning's goal, for the profile of the prompt.
    public Guid LearningGoalId { get; private set; }

    public string Subject { get; private set; }

    public string? Goal { get; private set; }

    public int Weeks { get; private set; }

    // Taken from the caller's token like a document's.
    public bool UsesTestDouble { get; private set; }

    // From a single topic: the worker takes its topics over without asking the user.
    public bool Direct { get; private set; }

    // What an ambiguous topic could mean, as JSON, read them with AreaList.
    public string? AreasJson { get; private set; }

    public OutlineStatus Status { get; private set; } = OutlineStatus.Pending;

    // The topics as JSON once it is ready, read them with TopicList.
    public string? TopicsJson { get; private set; }

    public string? Model { get; private set; }

    public string? PromptVersion { get; private set; }

    // The same user gets the topics again for the same input, null until ready
    public string? InputHash { get; private set; }

    public FailureCode? FailureCode { get; private set; }

    public string? FailureReason { get; private set; }

    // UTC.
    public DateTime CreatedAt { get; private set; }

    public DateTime? ReadyAt { get; private set; }

    // What the user made of the topics, null until confirmed. TopicsJson stays the AI's for Reuse
    public string? ConfirmedTopicsJson { get; private set; }

    public DateTime? ConfirmedAt { get; private set; }

    public int AiOutages { get; private set; }

    public DateTime? NextAttemptAt { get; private set; }

    public static TopicOutline Request(
        string ownerId, Guid learningGoalId, string subject, string? goal, int weeks, bool usesTestDouble, DateTime now, bool direct = false)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(weeks, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(weeks, MaxWeeks);
        ArgumentException.ThrowIfNullOrWhiteSpace(subject);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(subject.Length, SubjectMaxLength);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(goal?.Length ?? 0, GoalMaxLength);
        return new TopicOutline(ownerId, learningGoalId, subject, goal, weeks, usesTestDouble, direct, now);
    }

    // Whole weeks from today's study day to the exam, at least one and at most MaxWeeks.
    public static int WeeksUntil(DateOnly examDate, DateTime utcNow) =>
        Math.Clamp((examDate.DayNumber - StudyDay.Of(utcNow).DayNumber + 6) / 7, 1, MaxWeeks);

    // The confirmed topics, before that the AI's
    public IReadOnlyList<OutlineTopic> TopicList() => Read(ConfirmedTopicsJson ?? TopicsJson);

    public IReadOnlyList<string> AreaList() =>
        AreasJson is null ? [] : JsonSerializer.Deserialize<List<string>>(AreasJson, JsonSerializerOptions.Web) ?? [];

    // The names of a topic the user changed or added, no check has seen them
    public IReadOnlyList<string> NewNamesOf(OutlineTopic topic)
    {
        var checkedNames = Read(TopicsJson).SelectMany(item => item.Subtopics.Prepend(item.Name)).ToHashSet(StringComparer.Ordinal);
        return [.. topic.Subtopics.Prepend(topic.Name).Where(name => !checkedNames.Contains(name))];
    }

    private static List<OutlineTopic> Read(string? topicsJson) =>
        topicsJson is null ? [] : JsonSerializer.Deserialize<List<OutlineTopic>>(topicsJson, JsonSerializerOptions.Web) ?? [];

    public bool IsConfirmedWith(IReadOnlyList<OutlineTopic> topics) =>
        ConfirmedTopicsJson == JsonSerializer.Serialize(topics, JsonSerializerOptions.Web);

    public void Confirm(IReadOnlyList<OutlineTopic> topics, DateTime now)
    {
        if (Status != OutlineStatus.Ready || AreasJson is not null || ConfirmedAt is not null)
        {
            throw new InvalidOperationException($"Outline {Id} is {Status}, only a ready one can be confirmed once.");
        }

        ConfirmedTopicsJson = JsonSerializer.Serialize(topics, JsonSerializerOptions.Web);
        // MySQL cuts to microseconds, uncut the first answer would differ from the next.
        ConfirmedAt = new DateTime(now.Ticks - (now.Ticks % TimeSpan.TicksPerMicrosecond), DateTimeKind.Utc);
    }

    public void Finish(IReadOnlyList<OutlineTopic> topics, string model, string promptVersion, string inputHash, DateTime now) =>
        Finish(JsonSerializer.Serialize(topics, JsonSerializerOptions.Web), model, promptVersion, inputHash, now);

    // Ready too, but the user has to pick an area first
    public void AskBack(IReadOnlyList<string> areas, string model, string promptVersion, string inputHash, DateTime now)
    {
        if (!Direct || areas.Count == 0)
        {
            throw new InvalidOperationException($"Outline {Id} can't ask back.");
        }

        Finish("[]", model, promptVersion, inputHash, now);
        AreasJson = JsonSerializer.Serialize(areas, JsonSerializerOptions.Web);
    }

    // The topics of an earlier outline with the same input, without asking the AI
    public void Reuse(TopicOutline earlier, DateTime now)
    {
        if (earlier is not { Status: OutlineStatus.Ready, TopicsJson: { } topics, Model: { } model, PromptVersion: { } version, InputHash: { } hash }
            || earlier.OwnerId != OwnerId || earlier.UsesTestDouble != UsesTestDouble || earlier.Direct != Direct)
        {
            throw new InvalidOperationException($"Outline {earlier.Id} can't be reused for {Id}.");
        }

        Finish(topics, model, version, hash, now);
        AreasJson = earlier.AreasJson;
    }

    private void Finish(string topicsJson, string model, string promptVersion, string inputHash, DateTime now)
    {
        if (Status != OutlineStatus.Pending)
        {
            throw new InvalidOperationException($"Outline {Id} is {Status}, only a pending one can finish.");
        }

        Status = OutlineStatus.Ready;
        TopicsJson = topicsJson;
        Model = model;
        PromptVersion = promptVersion;
        InputHash = inputHash;
        ReadyAt = now;
        ClearOutages();
    }

    public void Fail(DocumentFailure failure)
    {
        Status = OutlineStatus.Failed;
        FailureCode = failure.Code;
        FailureReason = failure.Text[..Math.Min(failure.Text.Length, Document.FailureReasonMaxLength)];
        ClearOutages();
    }

    // Like Document.Postpone: false once the delays are used up, then it should fail.
    public bool Postpone(DateTime now, IReadOnlyList<TimeSpan> delays, TimeSpan? retryAfter)
    {
        if (AiOutages >= delays.Count)
        {
            return false;
        }

        var delay = delays[AiOutages];
        if (retryAfter > delay)
        {
            delay = retryAfter < Document.MaxOutageDelay ? retryAfter.Value : Document.MaxOutageDelay;
        }

        AiOutages++;
        NextAttemptAt = now + delay;
        return true;
    }

    private void ClearOutages()
    {
        AiOutages = 0;
        NextAttemptAt = null;
    }
}

// A topic of an outline with its subtopics, in the order to learn them.
public sealed record OutlineTopic(string Name, IReadOnlyList<string> Subtopics);

public enum OutlineStatus
{
    Pending,
    Ready,
    Failed,
}