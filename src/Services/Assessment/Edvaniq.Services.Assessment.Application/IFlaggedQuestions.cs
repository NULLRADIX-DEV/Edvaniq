using Edvaniq.Services.Assessment.Domain;

namespace Edvaniq.Services.Assessment.Application;

// The current user's questions, tracked for flagging
public interface IFlaggedQuestions
{
    Task<Question?> FindAsync(Guid id, CancellationToken cancellationToken);

    // Null if the team never released it
    Task<DateTime?> LastReleaseAsync(Guid id, CancellationToken cancellationToken);

    // False if another request flagged first, nothing of this one is stored then
    Task<bool> SaveAsync(CancellationToken cancellationToken);
}