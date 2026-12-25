using Edvaniq.Services.Planning.Application;

namespace Edvaniq.Services.Planning.Api;

internal static class ActiveTimeEndpoints
{
    public static IEndpointRouteBuilder MapActiveTimeEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/active-time", async (ActiveTimes times, CancellationToken cancellationToken) =>
        {
            var totals = await times.TotalsAsync(cancellationToken);
            return new ActiveTimeResponse(totals.TodaySeconds, totals.WeekSeconds);
        });

        return app;
    }
}

// both 0 without any session
internal sealed record ActiveTimeResponse(int TodaySeconds, int WeekSeconds);