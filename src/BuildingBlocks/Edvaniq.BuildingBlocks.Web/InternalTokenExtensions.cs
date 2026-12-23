using System.Security.Claims;

using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Edvaniq.BuildingBlocks.Web;

// Tokens one service gets for itself to ask another (docs/tokens.md). They carry their own audience, so the normal check
// of every service and the gateway turns them away with 401: such a token never acts as a user. Only an endpoint that
// asks for it with RequireInternalClient takes one, and only from the clients it names.
public static class InternalTokenExtensions
{
    public const string Audience = "edvaniq-internal";

    public const string Scheme = "Internal";

    private const string ClientClaim = "client_id";

    // Call it after AddTokenValidation. Issuer and where the keys come from are read from the Bearer section, only the
    // audience differs. Read from the configuration, not from the Bearer options: those come from the same options
    // monitor, and asking it while it builds the Internal options blocks for good.
    public static TBuilder AddInternalTokenValidation<TBuilder>(this TBuilder builder) where TBuilder : IHostApplicationBuilder
    {
        builder.Services.AddAuthentication().AddJwtBearer(Scheme, options => options.MapInboundClaims = false);
        builder.Services.AddOptions<JwtBearerOptions>(Scheme)
            .Configure<IConfiguration>((options, configuration) =>
            {
                var bearer = configuration.GetSection($"Authentication:Schemes:{JwtBearerDefaults.AuthenticationScheme}");
                options.Authority = bearer["Authority"];
                options.MetadataAddress = bearer["MetadataAddress"] ?? "";
                if (bool.TryParse(bearer["RequireHttpsMetadata"], out var requireHttps))
                {
                    options.RequireHttpsMetadata = requireHttps;
                }

                string[] issuers = [.. bearer.GetSection("ValidIssuers").Get<string[]>() ?? [], .. bearer["ValidIssuer"] is { Length: > 0 } issuer ? [issuer] : Array.Empty<string>()];
                options.TokenValidationParameters.ValidIssuers = issuers;
                options.TokenValidationParameters.ValidAudiences = [Audience];
            });

        return builder;
    }

    // The client that calls, on an endpoint with RequireInternalClient
    public static string? InternalClient(this ClaimsPrincipal caller) => caller.FindFirst(ClientClaim)?.Value;

    // Only a token of one of these clients itself, its subject is the client and no user
    public static TBuilder RequireInternalClient<TBuilder>(this TBuilder endpoints, string clientId, params string[] otherClientIds)
        where TBuilder : IEndpointConventionBuilder =>
        endpoints.RequireAuthorization(policy => policy
            .AddAuthenticationSchemes(Scheme)
            .RequireAuthenticatedUser()
            .RequireClaim(ClientClaim, [clientId, .. otherClientIds])
            // Runs without a token too, even though that fails above
            .RequireAssertion(context => context.User.FindFirst(ClientClaim) is { } client
                && context.User.FindFirst(CurrentUser.IdClaim)?.Value == client.Value));
}