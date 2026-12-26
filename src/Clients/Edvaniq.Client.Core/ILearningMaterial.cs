namespace Edvaniq.Client.Core;

// The user's pasted texts (Content) and the topics their analysis brought (Knowledge), both through the web host.
public interface ILearningMaterial
{
    // The user's documents, newest first, without their text.
    Task<CallOutcome<IReadOnlyList<DocumentInfo>>> ListDocumentsAsync(CancellationToken cancellationToken = default);

    // Only call this and the upload once the user confirmed. Without a goal Content takes the default one.
    Task<CallOutcome<DocumentInfo>> PasteAsync(string? title, string text, Guid? learningGoalId = null, CancellationToken cancellationToken = default);

    // A refused file comes back as Rejected or TooLarge with Content's message.
    Task<CallOutcome<DocumentInfo>> UploadAsync(string fileName, Stream content, Guid? learningGoalId = null, CancellationToken cancellationToken = default);

    // Starts the analysis of a failed document again, the same document goes on where it failed. One that isn't failed
    // (any more) comes back as Failed, the newest state tells what happened.
    Task<CallOutcome<DocumentInfo>> RetryAsync(Guid documentId, CancellationToken cancellationToken = default);

    // Ok also for one that is gone already. Without a choice the user's own cards stay.
    Task<CallOutcome<bool>> DeleteAsync(Guid documentId, bool? deleteOwnCards = null, CancellationToken cancellationToken = default);

    // #1220: the topics that would go along with the document, hidden ones included
    Task<CallOutcome<IReadOnlyList<Guid>>> RemovedTopicsAsync(Guid documentId, CancellationToken cancellationToken = default);

    // All of the user's topics on both levels, oldest first.
    Task<CallOutcome<IReadOnlyList<TopicInfo>>> ListTopicsAsync(CancellationToken cancellationToken = default);
}

public enum DocumentStatus
{
    Uploaded,
    Analyzing,
    Ready,
    Failed,
}

// A file stays Uploaded until the worker has read its text, one older than the default goal has no goal.
public sealed record DocumentInfo(
    Guid Id,
    string Title,
    DocumentStatus Status,
    DateTimeOffset CreatedAt,
    string? FailureReason = null,
    DocumentSource Source = DocumentSource.Text,
    string? Origin = null,
    string? Format = null,
    Guid? LearningGoalId = null,
    string? Step = null,
    bool WaitsForAi = false,
    bool OffersHelp = false);

// #555: where a running analysis stands, null from a Content that doesn't say
public static class DocumentSteps
{
    public const string Topics = "topics";
    public const string Questions = "questions";
}

// #285: file kinds as Content names them, null for pasted text, an unknown one is just a file
public static class DocumentFormats
{
    public const string Pdf = "Pdf";
    public const string Docx = "Docx";
    public const string Text = "Text";
    public const string Markdown = "Markdown";
}

// As Content names them (#349, #411). Only synthetic is text the AI wrote without material. Demo and anything this app
// doesn't know yet count as material: they have a real source.
public static class DocumentOrigins
{
    public const string Material = "material";
    public const string Synthetic = "synthetic";
    public const string Demo = "demo";

    public static bool IsSynthetic(string? origin) => origin == Synthetic;

    public static bool IsDemo(string? origin) => origin == Demo;
}

public enum DocumentSource
{
    Text,
    File,
}

// A topic of the upper level with its subtopics. DocumentId names the document whose analysis brought it first, null for
// a topic that came another way. Later documents only add sections to it.
// Hidden comes only when hidden ones are asked for (#286), a subtopic counts as hidden under a hidden topic.
// An empty LearningGoalId means none.
public sealed record TopicInfo(
    Guid Id, string Name, IReadOnlyList<SubtopicInfo> Subtopics, Guid? DocumentId = null, bool Hidden = false, Guid? LearningGoalId = null);

public sealed record SubtopicInfo(Guid Id, string Name, Guid? DocumentId = null, bool Hidden = false);

public enum CallResult
{
    Ok,

    // Nobody is signed in any more, the login ran out or ended elsewhere.
    SignedOut,

    // The service refused what was sent and said why (Messages).
    Rejected,

    // Too big to get through at all.
    TooLarge,

    // A limit or the pause of the AI holds it up for now. Messages says why and when it goes on, if the service said.
    Limited,

    // There is no such thing for this user, or not any more.
    NotFound,

    // It's there, but what was asked for isn't ready yet, the questions of a new topic for instance.
    NotReady,

    // Changed elsewhere since it was read, nothing was saved.
    Conflict,

    // Did not get through: no connection, no answer in time, an error of the server.
    Failed,
}

// How a call ended. A failed call names the trace of the problem the host answered with, if there was one.
// A rejection of a form can name its message per field (FieldErrors, keyed by the field's name as the service has it).
public sealed record CallOutcome<T>(
    CallResult Result,
    T? Value = default,
    string? TraceId = null,
    IReadOnlyList<string>? Messages = null,
    IReadOnlyDictionary<string, string>? FieldErrors = null,
    TimeSpan? RetryAfter = null)
{
    // What a page shows about a failure, null when there is nothing to add.
    public CallProblem? Problem => Result == CallResult.Limited
        ? new(TraceId, Messages is [var sentence, ..] ? sentence : CallProblem.TooMany)
        : TraceId is not null ? new(TraceId) : null;

    public static readonly CallOutcome<T> SignedOut = new(CallResult.SignedOut);

    public static CallOutcome<T> Ok(T value) => new(CallResult.Ok, value);

    public static CallOutcome<T> Failed(string? traceId = null) => new(CallResult.Failed, TraceId: traceId);
}

// Limit is the sentence for the user when a limit stopped the call.
public sealed record CallProblem(string? TraceId = null, string? Limit = null)
{
    // Same words as the gateway, for an answer without its sentence.
    public const string TooMany = "Zu viele Anfragen in kurzer Zeit. Warte einen Moment und versuch es dann noch einmal.";

    // The hint shown stays until the reason changes, a new trace alone would announce it again.
    public static CallProblem? Keep(CallProblem? shown, CallProblem? next) => shown?.Limit is null == next?.Limit is null ? shown : next;
}