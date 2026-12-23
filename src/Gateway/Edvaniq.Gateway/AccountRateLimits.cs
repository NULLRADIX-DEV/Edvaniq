using System.Globalization;
using System.Threading.RateLimiting;

using Microsoft.Extensions.Options;

namespace Edvaniq.Gateway;

// Keeps one account from flooding a service or the AI bill, whichever client it uses.
// Routes name their limit as RateLimiterPolicy, the count is in memory of the one gateway.
public static class AccountRateLimits
{
    public const string Section = "RateLimits";

    public const string Ai = "ai";

    public const string Answers = "answers";

    public const string Sessions = "sessions";

    public const string Password = "password";

    public const string Demo = "demo";

    public const string Changes = "changes";

    public const string Reads = "reads";

    public static readonly IReadOnlyList<string> Policies = [Ai, Answers, Sessions, Password, Demo, Changes, Reads];

    // The token handler keeps "sub" as it is (AddTokenValidation).
    private const string AccountClaim = "sub";

    private const string ClientClaim = "client_id";

    // No numbers and no window, the user only needs to know it passes.
    public const string TooMany = "Zu viele Anfragen in kurzer Zeit. Warte einen Moment und versuch es dann noch einmal.";

    // When the limiter names no time: one segment of the window.
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(1);

    private const int Segments = 6;

    public static IServiceCollection AddAccountRateLimits(this IServiceCollection services)
    {
        services.AddOptions<Dictionary<string, AccountLimit>>()
            .BindConfiguration(Section)
            .Validate(
                limits => Policies.All(policy => limits.TryGetValue(policy, out var limit) && limit.PermitsPerMinute > 0),
                $"{Section} needs PermitsPerMinute above 0 for {string.Join(", ", Policies)}.")
            .ValidateOnStart();

        services.AddRateLimiter(options =>
        {
            foreach (var policy in Policies)
            {
                options.AddPolicy(policy, context =>
                {
                    // A client's own token names the client as sub too. The web host limits what it sends as itself.
                    if (context.User.FindFirst(AccountClaim)?.Value is not { Length: > 0 } account
                        || account == context.User.FindFirst(ClientClaim)?.Value)
                    {
                        return RateLimitPartition.GetNoLimiter("");
                    }

                    var permits = context.RequestServices.GetRequiredService<IOptions<Dictionary<string, AccountLimit>>>()
                        .Value[policy].PermitsPerMinute;
                    return RateLimitPartition.GetSlidingWindowLimiter(account, _ => new SlidingWindowRateLimiterOptions
                    {
                        PermitLimit = permits,
                        Window = Window,
                        SegmentsPerWindow = Segments,
                        QueueLimit = 0,
                    });
                });
            }

            options.OnRejected = async (rejected, cancellationToken) =>
            {
                var wait = rejected.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter) ? retryAfter : Window / Segments;
                rejected.HttpContext.Response.Headers.RetryAfter =
                    ((int)Math.Ceiling(wait.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
                rejected.HttpContext.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(AccountRateLimits))
                    .LogWarning("An account went over the limit for {Path}.", rejected.HttpContext.Request.Path);
                await Results.Problem(statusCode: StatusCodes.Status429TooManyRequests, title: TooMany)
                    .ExecuteAsync(rejected.HttpContext);
            };
        });

        return services;
    }
}

internal sealed class AccountLimit
{
    public int PermitsPerMinute { get; set; }
}