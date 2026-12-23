using Edvaniq.Services.LearningEngine.Domain;

namespace Edvaniq.Services.LearningEngine.Application;

// The flagged items of all users, the handlers run without a current user
public interface IFlaggedItems
{
    Task<FlaggedItem?> FindAsync(string ownerId, Guid itemId, CancellationToken cancellationToken);

    void Add(FlaggedItem item);
}