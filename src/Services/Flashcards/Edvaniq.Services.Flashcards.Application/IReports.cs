using Edvaniq.Services.Flashcards.Domain;

namespace Edvaniq.Services.Flashcards.Application;

// The flagged cards of every user, for the operator's command only
public interface IReports
{
    // Not handled yet, oldest first, both directions of a card as one
    Task<IReadOnlyList<Report>> ListOpenAsync(CancellationToken cancellationToken);

    // Either direction handles both. False if the id has no open report.
    Task<bool> HandleAsync(Guid cardId, CancellationToken cancellationToken);
}

// Generated is null once the user wrote any of the text, that stays theirs.
public sealed record Report(Guid CardId, DateTime FlaggedAt, ReportReason? Reason, GeneratedText? Generated);

public sealed record GeneratedText(string Front, string Back, string? Explanation, string ModelId, string PromptVersion);