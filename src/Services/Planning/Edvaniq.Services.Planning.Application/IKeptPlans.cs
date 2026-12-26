using Edvaniq.Services.Planning.Domain;

namespace Edvaniq.Services.Planning.Application;

// the plan of today and tomorrow as it was worked out last (#524)
public interface IKeptPlans
{
    Task<KeptPlan> ReadAsync(string ownerId, DateOnly studyDay, CancellationToken cancellationToken);

    // false when the stored plan is no longer the one this was worked out from
    Task<bool> TryStoreAsync(string ownerId, KeptPlan plan, CancellationToken cancellationToken);
}