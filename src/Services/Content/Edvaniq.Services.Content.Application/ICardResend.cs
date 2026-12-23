namespace Edvaniq.Services.Content.Application;

// Across all users, for the operator's command only.
public interface ICardResend
{
    // Sends every card that never went to Flashcards, each one once.
    Task<ResendResult> ResendAsync(CancellationToken cancellationToken);
}

// LeftOut: their document or user went away, or another run was faster.
public sealed record ResendResult(int Sent, int LeftOut);