using Edvaniq.Services.Flashcards.Domain;

namespace Edvaniq.Services.Flashcards.Application;

// The flagged cards of every user, for the operator's command only
public interface IReports
{
    // Not decided yet, oldest first, both directions of a card as one
    Task<IReadOnlyList<Report>> ListOpenAsync(CancellationToken cancellationToken);

    // Either direction releases both, they are learned again and count again
    Task<ReleaseResult> ReleaseAsync(Guid cardId, CancellationToken cancellationToken);

    // Only a generated card with its own text, for good and with its answers
    Task<DeleteResult> DeleteAsync(Guid cardId, CancellationToken cancellationToken);
}

public enum ReleaseResult
{
    NoOpenReport,
    Released,

    // Released before, the same event went out once more
    SentAgain,
}

public enum DeleteResult
{
    NoOpenReport,
    Deleted,
    WrittenByUser,
}

// Generated is null once the user wrote any of the text, that stays theirs.
public sealed record Report(Guid CardId, DateTime FlaggedAt, ReportReason? Reason, GeneratedText? Generated);

public sealed record GeneratedText(string Front, string Back, string? Explanation, string ModelId, string PromptVersion);