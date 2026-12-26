using Edvaniq.Services.Content.Domain;

namespace Edvaniq.Services.Content.Application;

// The documents of the current user. Infrastructure implements it, the owner filter keeps other users' documents out.
public interface IDocuments
{
    // Text and title must have passed Document.CheckText and Document.CheckTitle. The confirmation must have passed
    // MaterialConfirmation.Check, the document keeps it with the time.
    Task<Document> PasteAsync(LearningGoalInfo learningGoal, string? title, string text, string confirmation, CancellationToken cancellationToken);

    // The file must be stored and its content must have passed FileCheck.
    Task<Document> UploadAsync(
        LearningGoalInfo learningGoal, string? fileName, Guid fileId, FileFormat format, string contentHash, string confirmation,
        CancellationToken cancellationToken);

    // How many documents of the user the learning goal holds, whatever their status.
    Task<int> CountInGoalAsync(Guid learningGoalId, CancellationToken cancellationToken);

    // Newest first.
    Task<IReadOnlyList<DocumentSummary>> ListAsync(CancellationToken cancellationToken);

    Task<Document?> FindAsync(Guid id, CancellationToken cancellationToken);

    // The sections in the order of the text, each with its pages (#294). Null when the user has no such document.
    Task<IReadOnlyList<SectionPlace>?> SectionsAsync(Guid id, CancellationToken cancellationToken);

    // Where a section comes from, to open it at its place (#350). Null when the user has no such section.
    Task<SectionSource?> SourceAsync(Guid sectionId, CancellationToken cancellationToken);

    // Starts a failed analysis again (Document.Retry). The document is null when the user has none with this id.
    Task<(RetryResult Result, Document? Document)> RetryAsync(Guid id, CancellationToken cancellationToken);

    // Puts a ready document back to waiting for its questions (Document.ReopenForQuestions), for the operator (#1018).
    Task<ReopenResult> ReopenAsync(Guid id, CancellationToken cancellationToken);

    // False when the user has no such document. Null for deleteOwnCards keeps the cards they wrote.
    Task<bool> DeleteAsync(Guid id, bool? deleteOwnCards, CancellationToken cancellationToken);
}

public enum RetryResult
{
    Started,

    NotFound,

    // Not failed, or someone else started it again first.
    NotFailed,
}

public enum ReopenResult
{
    Reopened,

    NotFound,

    // Still in analysis, failed, or changed by someone else meanwhile.
    NotReady,
}

// Where a section stands: Position counts from 0 in the text, the pages are null for pasted text.
public sealed record SectionPlace(Guid SectionId, int Position, int? PageFrom, int? PageTo);

// A document without its text.
public sealed record DocumentSummary(
    Guid Id, string Title, DocumentStatus Status, string? FailureReason, FailureCode? FailureCode, DateTime CreatedAt, bool IsFromFile,
    DocumentOrigin Origin, FileFormat? Format, Guid? LearningGoalId, DateTime? AnalyzedAt, int AiOutages, DateTime? NextAttemptAt);

// A section at its place in the original: a PDF opens at its pages, any other document shows the section in Window.
public sealed record SectionSource(
    Guid DocumentId, Guid SectionId, int Position, string Title, FileFormat? Format, bool HasFile, int? PageFrom, int? PageTo, SourceWindow? Window,
    DocumentOrigin Origin);