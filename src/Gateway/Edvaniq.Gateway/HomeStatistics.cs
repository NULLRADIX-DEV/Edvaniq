using System.Net;
using System.Text.Json;

using Microsoft.AspNetCore.Authentication.JwtBearer;

namespace Edvaniq.Gateway;

// #566: the numbers on Home in one answer, a part is null while its service fails
internal static partial class HomeStatistics
{
    public const string Path = "/statistics";

    public static readonly TimeSpan PartTimeout = TimeSpan.FromSeconds(2);

    private const string ClientName = nameof(HomeStatistics);

    public static IServiceCollection AddHomeStatistics(this IServiceCollection services)
    {
        // One try only, a second one would hold up the part already there
#pragma warning disable EXTEXP0001
        services.AddHttpClient(ClientName).RemoveAllResilienceHandlers();
#pragma warning restore EXTEXP0001
        return services;
    }

    public static void MapHomeStatistics(this IEndpointRouteBuilder app) =>
        app.MapGet(Path, async (HttpContext context, IHttpClientFactory clients, IConfiguration configuration, ILoggerFactory loggers) =>
        {
            var logger = loggers.CreateLogger(typeof(HomeStatistics));
            var parts = await Task.WhenAll(PartAsync("planning", "/active-time"), PartAsync("learningengine", "/statistics"));

            // The account is gone, that's no missing part
            if (parts.Any(part => part.Status == HttpStatusCode.Unauthorized))
            {
                context.Response.Headers.WWWAuthenticate = JwtBearerDefaults.AuthenticationScheme;
                return Results.Problem(statusCode: StatusCodes.Status401Unauthorized, detail: TokenProblems.NeedsToken);
            }

            return Results.Ok(new HomeStatisticsResponse(parts[0].Body, parts[1].Body));

            async Task<(HttpStatusCode? Status, JsonElement? Body)> PartAsync(string cluster, string path)
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
                timeout.CancelAfter(PartTimeout);
                try
                {
                    using var client = clients.CreateClient(ClientName);
                    using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(AddressOf(configuration, cluster), path));
                    request.Headers.TryAddWithoutValidation("Authorization", context.Request.Headers.Authorization.ToString());
                    using var response = await client.SendAsync(request, timeout.Token);
                    if (response.StatusCode == HttpStatusCode.OK)
                    {
                        return (response.StatusCode, await response.Content.ReadFromJsonAsync<JsonElement>(timeout.Token));
                    }

                    if (response.StatusCode != HttpStatusCode.Unauthorized)
                    {
                        PartMissing(logger, cluster, $"status {(int)response.StatusCode}");
                    }

                    return (response.StatusCode, null);
                }
                catch (Exception exception) when (!context.RequestAborted.IsCancellationRequested
                    && exception is HttpRequestException or OperationCanceledException or JsonException or IOException)
                {
                    PartMissing(logger, cluster, exception.GetType().Name);
                    return (null, null);
                }
            }
        }).RequireRateLimiting(AccountRateLimits.Reads);

    // The same target as the routes of the service
    private static Uri AddressOf(IConfiguration configuration, string cluster) =>
        new(configuration.GetRequiredSection($"ReverseProxy:Clusters:{cluster}:Destinations").GetChildren().Single()["Address"]!);

    [LoggerMessage(LogLevel.Warning, "The statistics lack the part of {Service}: {Reason}.")]
    private static partial void PartMissing(ILogger logger, string service, string reason);
}

internal sealed record HomeStatisticsResponse(JsonElement? ActiveTime, JsonElement? Learning);