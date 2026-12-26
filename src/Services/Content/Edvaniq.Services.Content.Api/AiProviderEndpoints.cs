using Edvaniq.Services.Content.Application;
using Edvaniq.Services.Content.Domain;

namespace Edvaniq.Services.Content.Api;

internal static class AiProviderEndpoints
{
    // Only for the smoke test, for everybody else the route isn't there
    public static IEndpointRouteBuilder MapAiProviderEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/ai/provider", async (ITestDoubleCaller caller, IAiProviderStatus status, CancellationToken cancellationToken) =>
            caller.UsesTestDouble
                ? Results.Ok(AiProviderResponse.From(await status.CurrentAsync(cancellationToken)))
                : Results.NotFound());

        return app;
    }
}

internal sealed record AiProviderResponse(string State, DateTime? Since, DateTime? CheckedAt)
{
    public static AiProviderResponse From(AiProviderCheck? check) =>
        new((check?.State ?? AiProviderHealth.Unknown).ToString(), check?.Since, check?.CheckedAt);
}