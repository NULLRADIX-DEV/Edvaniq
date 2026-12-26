using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Edvaniq.BuildingBlocks.AI;

// Two free questions to OpenRouter: is the key good, does anyone we allow serve the model
internal sealed class OpenAiCompatibleProbe(IHttpClientFactory httpClients, OpenAiCompatibleSettings settings) : IAiProviderProbe
{
    public const string HttpClientName = "ai-probe";

    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    // Share of answered requests in the last five minutes
    private const double UpFrom = 50;

    public async Task<AiProviderState> AskAsync(CancellationToken cancellationToken)
    {
        // The body names credit and label of the key, only the status counts
        var key = await GetAsync("key", _ => Task.FromResult(AiProviderState.Reachable), cancellationToken);
        return key != AiProviderState.Reachable
            ? key
            : await GetAsync($"models/{settings.Model}/endpoints", ServedAsync, cancellationToken);
    }

    private async Task<AiProviderState> GetAsync(
        string path, Func<HttpContent, Task<AiProviderState>> read, CancellationToken cancellationToken)
    {
        try
        {
            using var http = httpClients.CreateClient(HttpClientName);
            using var response = await http.GetAsync(path, cancellationToken);
            return response.StatusCode switch
            {
                HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => AiProviderState.Refused,
                _ when response.IsSuccessStatusCode => await read(response.Content),
                var status when AiFailure.IsTransient(new HttpRequestException(null, null, status)) => AiProviderState.Unreachable,
                _ => AiProviderState.Unknown,
            };
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested && AiFailure.IsTransient(exception))
        {
            return AiProviderState.Unreachable;
        }
    }

    private async Task<AiProviderState> ServedAsync(HttpContent content)
    {
        try
        {
            using var answer = await JsonDocument.ParseAsync(await content.ReadAsStreamAsync());
            var allowed = Allowed();
            return answer.RootElement.GetProperty("data").GetProperty("endpoints").EnumerateArray()
                .Any(endpoint => IsAllowed(endpoint, allowed) && IsUp(endpoint))
                ? AiProviderState.Reachable
                : AiProviderState.Unreachable;
        }
        catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            return AiProviderState.Unknown;
        }
    }

    // Empty allows everyone, an order without fallbacks binds like a list
    private List<string> Allowed()
    {
        if (settings.ExtraBody["provider"] is not JsonObject provider)
        {
            return [];
        }

        var slugs = provider["only"] as JsonArray
            ?? (provider["allow_fallbacks"]?.GetValueKind() == JsonValueKind.False ? provider["order"] as JsonArray : null);
        return [.. (slugs ?? []).OfType<JsonValue>().Select(slug => slug.TryGetValue<string>(out var text) ? text : null).OfType<string>()];
    }

    // A slug without a variant stands for all of them, one covers one/fp8
    private static bool IsAllowed(JsonElement endpoint, List<string> allowed) =>
        allowed.Count == 0
        || (endpoint.TryGetProperty("tag", out var tag) && tag.GetString() is { } name
            && allowed.Any(slug => name.Equals(slug, StringComparison.OrdinalIgnoreCase)
                || name.StartsWith(slug + "/", StringComparison.OrdinalIgnoreCase)));

    // Without traffic there is no share, then a negative status means out of service
    private static bool IsUp(JsonElement endpoint) =>
        endpoint.TryGetProperty("uptime_last_5m", out var uptime) && uptime.ValueKind == JsonValueKind.Number
            ? uptime.GetDouble() >= UpFrom
            : !endpoint.TryGetProperty("status", out var status) || status.ValueKind != JsonValueKind.Number || status.GetInt32() >= 0;
}