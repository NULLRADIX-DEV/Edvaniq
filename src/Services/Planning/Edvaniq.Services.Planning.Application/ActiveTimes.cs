using Edvaniq.Services.Planning.Domain;

namespace Edvaniq.Services.Planning.Application;

public sealed class ActiveTimes(IActiveTimeShares shares, TimeProvider time)
{
    public async Task<ActiveTimeTotals> TotalsAsync(CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow().UtcDateTime;
        return ActiveTimeTotals.Of(await shares.SinceAsync(now - ActiveTimeTotals.LongestWeek, cancellationToken), now);
    }
}