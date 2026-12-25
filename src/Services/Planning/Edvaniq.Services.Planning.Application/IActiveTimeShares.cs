using Edvaniq.Services.Planning.Domain;

namespace Edvaniq.Services.Planning.Application;

// The sessions of the current user, running or ended.
public interface IActiveTimeShares
{
    // Those with a signal since then.
    Task<IReadOnlyList<ActiveTimeShare>> SinceAsync(DateTime utc, CancellationToken cancellationToken);
}