namespace Edvaniq.Services.Content.Application;

// The rejected documents of every user, for the operator's command only
public interface IRejectedDocuments
{
    // Oldest first, without their text
    Task<IReadOnlyList<RejectedDocument>> FindAsync(string title, CancellationToken cancellationToken);

    Task<RejectedDocument?> FindAsync(Guid id, CancellationToken cancellationToken);

    Task<ReleaseResult> ReleaseAsync(Guid id, CancellationToken cancellationToken);
}

// Locked ones come without reason and text
public sealed record RejectedDocument(Guid Id, DateTime CreatedAt, bool Locked, string? Reason, string? Text);

public enum ReleaseResult
{
    Released,
    Locked,
    NotRejected,
}