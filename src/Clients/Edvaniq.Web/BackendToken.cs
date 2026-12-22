using System.Threading.RateLimiting;

using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

using Yarp.ReverseProxy.Model;
using Yarp.ReverseProxy.Transforms;

namespace Edvaniq.Web;

// The token the backend sees for a call from the browser. Only routes with the metadata BackendToken=true carry it: what
// the browser sent as Authorization has already been removed there, the token takes its place. The browser never gets
// to see it. With a login it is the user's token from the session cookie. With a guest session it is the web host's own
// technical token from Identity, which only the ping of the smoke test needs. A route that wants a user says so with
// AuthorizationPolicy "user".
public static class BackendToken
{
    public const string MetadataKey = "BackendToken";

    // On the route that deletes the account, with a 204 every login of it ends.
    public const string EndsAccountKey = "EndsAccount";

    private const string UserTokenSent = "edvaniq-user-token-sent";

    public static IReverseProxyBuilder AddBackendToken(this IReverseProxyBuilder proxy)
    {
        proxy.Services.AddOptions<BackendTokenOptions>()
            .BindConfiguration(BackendTokenOptions.Section)
            .Validate(options => !string.IsNullOrEmpty(options.ClientSecret), "BackendToken:ClientSecret is missing.")
            .Validate(
                options => options.PerClientPerMinute > 0 && options.TotalPerMinute > 0,
                "BackendToken:PerClientPerMinute and BackendToken:TotalPerMinute must be above 0.")
            .ValidateOnStart();
        proxy.Services.TryAddSingleton(TimeProvider.System);
        proxy.Services.AddHttpClient(nameof(BackendTokens));
        proxy.Services.AddSingleton<BackendTokens>();

        // Anyone can start a guest session and send what carries the technical token, and the ping writes a row each
        // time. So these calls count, per client address and in total, and the database gets at most TotalPerMinute
        // writes a minute however many addresses send. Beyond that the answer is 429. Calls of a signed-in user carry
        // the user's own token and pass freely like all other calls: a class behind one address polls its documents. The
        // client address is the browser's, behind nginx from X-Forwarded-For (Program.cs).
        proxy.Services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.GlobalLimiter = PartitionedRateLimiter.CreateChained(
                Limit(context => "client:" + context.Connection.RemoteIpAddress, limits => limits.PerClientPerMinute),
                Limit(_ => "total", limits => limits.TotalPerMinute));
        });

        proxy.AddTransforms(context =>
        {
            if (context.Route.Metadata?.GetValueOrDefault(MetadataKey) != "true")
            {
                return;
            }

            context.AddRequestTransform(AddTokenAsync);
            context.AddResponseTransform(EndRejectedLoginAsync);
            if (context.Route.Metadata.GetValueOrDefault(EndsAccountKey) == "true")
            {
                context.AddResponseTransform(EndDeletedAccountAsync);
            }
        });

        return proxy;
    }

    // The backend turns the user's token away, so the account is gone (docs/tokens.md#gültigkeit). The login ends like a
    // logout, and every later call gets 401 here without reaching the backend. Only for the user's own token and only
    // for 401: the technical token, a 403 or an outage end nothing.
    private static async ValueTask EndRejectedLoginAsync(ResponseTransformContext transform)
    {
        if (transform.ProxyResponse?.StatusCode == System.Net.HttpStatusCode.Unauthorized
            && transform.HttpContext.Items.ContainsKey(UserTokenSent))
        {
            await WebSession.EndLoginAsync(transform.HttpContext);
        }
    }

    private static async ValueTask EndDeletedAccountAsync(ResponseTransformContext transform)
    {
        if (transform.ProxyResponse?.StatusCode == System.Net.HttpStatusCode.NoContent
            && transform.HttpContext.Items.ContainsKey(UserTokenSent))
        {
            await WebSession.EndAccountAsync(transform.HttpContext);
        }
    }

    // A window of a minute per key for calls with the technical token. The keys never meet the one of the other calls.
    private static PartitionedRateLimiter<HttpContext> Limit(Func<HttpContext, string> key, Func<BackendTokenOptions, int> permits) =>
        PartitionedRateLimiter.Create<HttpContext, string>(context =>
        {
            if (context.GetEndpoint()?.Metadata.GetMetadata<RouteModel>()?.Config.Metadata?.GetValueOrDefault(MetadataKey) != "true"
                || WebSession.IsUser(context.User))
            {
                return RateLimitPartition.GetNoLimiter("free");
            }

            var limits = context.RequestServices.GetRequiredService<IOptions<BackendTokenOptions>>().Value;
            return RateLimitPartition.GetFixedWindowLimiter(key(context), _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = permits(limits),
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
            });
        });

    // Without a token the call would only fail at the service. Setting the status here keeps YARP from forwarding it.
    private static async ValueTask AddTokenAsync(RequestTransformContext transform)
    {
        var context = transform.HttpContext;
        try
        {
            var token = WebSession.IsUser(context.User)
                ? await context.GetTokenAsync(WebSession.TokenName)
                : await context.RequestServices.GetRequiredService<BackendTokens>().GetAsync(context.RequestAborted);
            if (string.IsNullOrEmpty(token))
            {
                throw new InvalidOperationException("The login carries no token.");
            }

            transform.ProxyRequest.Headers.Authorization = new("Bearer", token);
            if (WebSession.IsUser(context.User))
            {
                context.Items[UserTokenSent] = true;
            }
        }
        catch (Exception exception) when (!context.RequestAborted.IsCancellationRequested)
        {
            context.RequestServices.GetRequiredService<ILogger<BackendTokens>>()
                .LogWarning(exception, "No token from Identity, the call to {Path} is not forwarded.", context.Request.Path);
            context.Response.StatusCode = StatusCodes.Status502BadGateway;
        }
    }
}

// The section BackendToken. The client secret comes only from the environment.
internal sealed class BackendTokenOptions
{
    public const string Section = "BackendToken";

    public string TokenEndpoint { get; set; } = "";

    public string ClientId { get; set; } = "";

    public string ClientSecret { get; set; } = "";

    public int PerClientPerMinute { get; set; }

    public int TotalPerMinute { get; set; }
}