using System.Net.Http.Headers;

using Edvaniq.BuildingBlocks.Web;
using Edvaniq.Services.Identity.Api.Tokens;
using Edvaniq.Services.Identity.Application;
using Edvaniq.Services.Identity.Infrastructure;

using Microsoft.Extensions.Options;

namespace Edvaniq.Services.Identity.Api.Accounts;

// Identity signs its own internal token, it needs no client secret for that.
internal sealed class ServiceDeletionConfirmations(IHttpClientFactory clients, IOptions<DeletionOptions> options, TokenIssuer tokens)
    : IDeletionConfirmations
{
    private const string ClientId = "identity";

    private static readonly TokenClient Client = new() { Audience = InternalTokenExtensions.Audience };

    public async Task<bool> IsConfirmedAsync(string service, string userHash, CancellationToken cancellationToken)
    {
        // One client per service, otherwise they would share a circuit breaker.
        using var client = clients.CreateClient($"deletion-{service}");
        using var request = new HttpRequestMessage(
            HttpMethod.Get, new Uri(new Uri(options.Value.Services[service]), $"/internal/deleted-users/{userHash}"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokens.Issue(ClientId, Client));

        using var response = await client.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
        var state = await response.Content.ReadFromJsonAsync<DeletedUserState>(cancellationToken);
        return state is { Swept: true };
    }

    private sealed record DeletedUserState(bool Swept);
}