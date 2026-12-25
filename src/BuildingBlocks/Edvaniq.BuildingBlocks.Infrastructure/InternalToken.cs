using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Serialization;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Edvaniq.BuildingBlocks.Infrastructure;

// A service's own token for internal endpoints of other services, one fetch at a time
internal sealed class InternalToken(IHttpClientFactory httpClientFactory, IOptions<InternalTokenOptions> options, TimeProvider time)
{
    public const string ClientName = "identity";

    public static readonly Uri IdentityAddress = new("https+http://identity-api");

    private static readonly TimeSpan RenewBeforeExpiry = TimeSpan.FromMinutes(1);

    private readonly SemaphoreSlim gate = new(1, 1);
    private (string Value, DateTimeOffset RenewAt)? current;

    public async Task<string> GetAsync(CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            if (current is { } token && time.GetUtcNow() < token.RenewAt)
            {
                return token.Value;
            }

            var requestedAt = time.GetUtcNow();
            using var form = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "client_credentials",
                ["client_id"] = options.Value.ClientId,
                ["client_secret"] = options.Value.ClientSecret,
            });
            using var client = httpClientFactory.CreateClient(ClientName);
            using var response = await client.PostAsync(new Uri("connect/token", UriKind.Relative), form, cancellationToken);
            response.EnsureSuccessStatusCode();
            var answer = await response.Content.ReadFromJsonAsync<TokenResponse>(cancellationToken);
            if (string.IsNullOrEmpty(answer?.AccessToken) || answer.ExpiresIn <= 0)
            {
                throw new InvalidOperationException("Identity answered without a usable token.");
            }

            var lifetime = TimeSpan.FromSeconds(answer.ExpiresIn);
            var renewAfter = lifetime > 2 * RenewBeforeExpiry ? lifetime - RenewBeforeExpiry : lifetime / 2;
            current = (answer.AccessToken, requestedAt + renewAfter);
            return answer.AccessToken;
        }
        finally
        {
            gate.Release();
        }
    }

    private sealed record TokenResponse(
        [property: JsonPropertyName("access_token")] string? AccessToken,
        [property: JsonPropertyName("expires_in")] int ExpiresIn);
}

internal sealed class InternalTokenHandler(InternalToken token) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await token.GetAsync(cancellationToken));
        return await base.SendAsync(request, cancellationToken);
    }
}

// ClientId is set in code, the secret comes only from the environment.
internal sealed class InternalTokenOptions
{
    public const string Section = "InternalToken";

    public string ClientId { get; set; } = "";

    public string ClientSecret { get; set; } = "";
}

public static class InternalTokenClientExtensions
{
    // The service's client at Identity, the start fails without its secret
    public static IServiceCollection AddInternalToken(this IServiceCollection services, string clientId)
    {
        services.AddOptions<InternalTokenOptions>()
            .BindConfiguration(InternalTokenOptions.Section)
            .Configure(options => options.ClientId = clientId)
            .Validate(options => options.ClientSecret.Length > 0, "InternalToken:ClientSecret is missing.")
            .ValidateOnStart();
        services.AddSingleton<InternalToken>();
        services.AddTransient<InternalTokenHandler>();
        services.AddHttpClient(InternalToken.ClientName, client => client.BaseAddress = InternalToken.IdentityAddress);
        return services;
    }

    // Every request of this client carries the service's own token.
    public static IHttpClientBuilder WithInternalToken(this IHttpClientBuilder client) => client.AddHttpMessageHandler<InternalTokenHandler>();
}