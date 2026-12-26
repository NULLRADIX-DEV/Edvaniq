using Edvaniq.BuildingBlocks.Domain;

namespace Edvaniq.Services.Content.Domain;

// One request to the AI provider for a user's document, with what it used and cost (docs/service-internals.md#ki-kosten).
// A call that asks again has one row per attempt under the same CallId. Never the prompt, the material or the answer.
// DocumentId is just a reference, cost outlives the document, AiUsageDay keeps the sums later
public sealed class AiAttempt : IOwnedByUser
{
    public const int PurposeMaxLength = 32;

    public const int ModelMaxLength = 128;

    public const int PromptVersionMaxLength = 32;

    // What the call was for.
    public const string Topics = "topics";

    public const string Questions = "questions";

    public const string Summary = "summary";

    // More questions for a pool that came out short (#339), apart from the first questions of a topic.
    public const string TopUp = "topup";

    // The check of material and output before anything goes on (#298).
    public const string Moderation = "moderation";

    // The topics of an outline, a call without a document.
    public const string Outline = "outline";

    // The learning text of a main topic without material (#563).
    public const string Lesson = "lesson";

    // Cards a user asked for on a topic.
    public const string Cards = "cards";

    private AiAttempt(
        Guid callId, int attempt, string ownerId, Guid documentId, string purpose, string model, string promptVersion,
        DateTime calledAt, long durationMs, long inputTokens, long outputTokens, decimal? cost, AiAttemptOutcome outcome,
        Guid? topicId, Guid? summaryId, Guid? outlineId)
    {
        CallId = callId;
        Attempt = attempt;
        OwnerId = ownerId;
        DocumentId = documentId;
        Purpose = purpose;
        Model = model;
        PromptVersion = promptVersion;
        CalledAt = calledAt;
        DurationMs = durationMs;
        InputTokens = inputTokens;
        OutputTokens = outputTokens;
        Cost = cost;
        Outcome = outcome;
        TopicId = topicId;
        SummaryId = summaryId;
        OutlineId = outlineId;
    }

    public Guid Id { get; private set; } = Guid.NewGuid();

    public Guid CallId { get; private set; }

    // 1 for the first attempt of the call.
    public int Attempt { get; private set; }

    public string OwnerId { get; private set; }

    // Guid.Empty for a call without a document, an outline.
    public Guid DocumentId { get; private set; }

    public string Purpose { get; private set; }

    public string Model { get; private set; }

    public string PromptVersion { get; private set; }

    // When the attempt started, UTC.
    public DateTime CalledAt { get; private set; }

    public long DurationMs { get; private set; }

    public long InputTokens { get; private set; }

    public long OutputTokens { get; private set; }

    // In the provider's billing currency (US dollars). Null when unknown: a failed attempt, or a model without a price.
    public decimal? Cost { get; private set; }

    public AiAttemptOutcome Outcome { get; private set; }

    // What the call was about beyond the document (#417): the topic of its questions, or the summary. Null before #417
    // and for the topics of a document.
    public Guid? TopicId { get; private set; }

    public Guid? SummaryId { get; private set; }

    public Guid? OutlineId { get; private set; }

    public static AiAttempt Of(
        Guid callId, int attempt, Document document, string purpose, string model, string promptVersion,
        DateTime calledAt, TimeSpan duration, long inputTokens, long outputTokens, decimal? cost, AiAttemptOutcome outcome,
        AiReference reference = default) =>
        Of(callId, attempt, document.OwnerId, document.Id, purpose, model, promptVersion, calledAt, duration, inputTokens, outputTokens,
            cost, outcome, reference);

    public static AiAttempt Of(
        Guid callId, int attempt, string ownerId, Guid documentId, string purpose, string model, string promptVersion,
        DateTime calledAt, TimeSpan duration, long inputTokens, long outputTokens, decimal? cost, AiAttemptOutcome outcome,
        AiReference reference) =>
        new(callId, attempt, ownerId, documentId, Cut(purpose, PurposeMaxLength), Cut(model, ModelMaxLength),
            Cut(promptVersion, PromptVersionMaxLength), calledAt, (long)duration.TotalMilliseconds, inputTokens, outputTokens, cost, outcome,
            reference.TopicId, reference.SummaryId, reference.OutlineId);

    // The model name comes from the provider, a long one must not lose the row.
    private static string Cut(string value, int length) => value.Length <= length ? value : value[..length];
}

public enum AiAttemptOutcome
{
    Answered,

    Unusable,

    Failed,
}
// What an AI call is about beyond its document, for the cost log. Default for the topics of a document.
public readonly record struct AiReference(Guid? TopicId = null, Guid? SummaryId = null, Guid? OutlineId = null)
{
    public static AiReference Topic(Guid topicId) => new(TopicId: topicId);

    public static AiReference Summary(Guid summaryId) => new(SummaryId: summaryId);

    public static AiReference Outline(Guid outlineId) => new(OutlineId: outlineId);
}