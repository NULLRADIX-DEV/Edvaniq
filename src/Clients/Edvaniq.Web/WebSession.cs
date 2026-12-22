using System.Buffers.Text;
using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.RateLimiting;

using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Edvaniq.Web;

// The session between browser and web host. The browser only ever holds this cookie: encrypted, out of reach of
// scripts, sent only over HTTPS and only to this site. Whatever the backend needs to know about the caller, the web
// host adds on the server side.
//
// A login (POST /session/login) puts the user's token from Identity into the cookie, encrypted like the rest of it, and
// the session ends with the token. POST /session starts a technical guest session without a user, only for the smoke
// test after a deploy. Pages with [Authorize] want a login, a guest session is not enough for them.
public static class WebSession
{
    public const string Policy = "session";
    public const string UserPolicy = "user";
    public const string CookieName = "__Host-edvaniq-session";
    public const string IdClaim = "sid";
    public const string KindClaim = "kind";
    public const string AccountClaim = "account";
    public const string UserKind = "user";
    public const string TokenName = "access_token";
    public const string LoginPage = "/login";

    // Caps every login. A deleted account is remembered this long.
    public static readonly TimeSpan LongestLogin = TimeSpan.FromHours(24);

    // Apart from the session ids, which never hold a colon.
    private const string AccountPrefix = "account:";

    public static IServiceCollection AddWebSession(this IServiceCollection services, IConfiguration configuration)
    {
        // The cookie lives only as long as the keys that encrypt it. On the server they sit in a directory of the
        // operating environment, so a session survives restarts, deploys and rollbacks. Without one, as locally and in
        // tests, the default ring applies. The fixed name keeps the ring independent of where the image puts the app.
        var dataProtection = services.AddDataProtection().SetApplicationName("Edvaniq.Web");
        var keys = configuration["DataProtection:KeysDirectory"];
        if (!string.IsNullOrEmpty(keys))
        {
            dataProtection.PersistKeysToFileSystem(new DirectoryInfo(keys));
        }

        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<EndedSessions>();
        services.AddWebLogin();

        services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
            .AddCookie(options =>
            {
                // __Host- makes the browser refuse the cookie unless it is Secure, has Path=/ and no Domain.
                options.Cookie.Name = CookieName;
                options.Cookie.HttpOnly = true;
                options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
                options.Cookie.SameSite = SameSiteMode.Strict;
                options.Cookie.Path = "/";
                options.ExpireTimeSpan = TimeSpan.FromHours(8);
                options.SlidingExpiration = true;
                options.LoginPath = LoginPage;
                options.ReturnUrlParameter = "returnUrl";

                // An API answers 401 and 403. A page leads to the login and comes back afterwards.
                options.Events.OnRedirectToLogin = context => Refuse(context, StatusCodes.Status401Unauthorized);
                options.Events.OnRedirectToAccessDenied = context => Refuse(context, StatusCodes.Status403Forbidden);

                // An ended login stays ended, even for a copy of its cookie. Same for a deleted account.
                options.Events.OnValidatePrincipal = async context =>
                {
                    var ended = context.HttpContext.RequestServices.GetRequiredService<EndedSessions>();
                    if (context.Principal?.FindFirstValue(IdClaim) is { } id && ended.HasEnded(id)
                        || context.Principal?.FindFirstValue(AccountClaim) is { } account && ended.HasEnded(AccountPrefix + account))
                    {
                        context.RejectPrincipal();
                        await context.HttpContext.SignOutAsync();
                    }
                };
            });

        // [Authorize] on a page means the default policy, so that is the login.
        var user = new Microsoft.AspNetCore.Authorization.AuthorizationPolicyBuilder()
            .RequireAuthenticatedUser()
            .RequireClaim(KindClaim, UserKind)
            .Build();
        services.AddAuthorizationBuilder()
            .AddPolicy(Policy, policy => policy.RequireAuthenticatedUser())
            .AddPolicy(UserPolicy, user)
            .SetDefaultPolicy(user);

        return services;
    }

    public static IEndpointRouteBuilder MapWebSessionEndpoints(this IEndpointRouteBuilder app)
    {
        var session = app.MapGroup("/session")
            .WithMetadata(new SkipStatusCodePagesAttribute());

        // Whether there is a session, a guest session included.
        session.MapGet("/", () => TypedResults.NoContent())
            .RequireAuthorization(Policy);

        // Whether a user is signed in, and as which account, as an opaque key. A guest session is none.
        session.MapGet("/user", (HttpContext context) =>
            IsUser(context.User)
                ? Results.Ok(new SessionUser(context.User.FindFirstValue(AccountClaim) ?? ""))
                : Results.StatusCode(StatusCodes.Status401Unauthorized));

        // Starting a session twice keeps the first one.
        session.MapPost("/", async (HttpContext context) =>
        {
            if (context.User.Identity?.IsAuthenticated != true)
            {
                var identity = new ClaimsIdentity(
                    [new Claim(IdClaim, Guid.NewGuid().ToString("N"))],
                    CookieAuthenticationDefaults.AuthenticationScheme);
                await context.SignInAsync(new ClaimsPrincipal(identity));
            }

            return TypedResults.NoContent();
        });

        session.MapPost("/login", WebLogin.LoginAsync)
            .RequireRateLimiting(WebLogin.RateLimitPolicy);

        session.MapDelete("/", async (HttpContext context) =>
        {
            await EndLoginAsync(context);
            return TypedResults.NoContent();
        });

        return app;
    }

    // Ends the session for good: an ended login stays ended, even for a copy of its cookie.
    internal static async Task EndLoginAsync(HttpContext context)
    {
        await EndAsync(context);
        await context.SignOutAsync();
    }

    // Ends this login now and every other one of the account with its next request.
    internal static async Task EndAccountAsync(HttpContext context)
    {
        if (context.User.FindFirstValue(AccountClaim) is { } account)
        {
            var services = context.RequestServices;
            services.GetRequiredService<EndedSessions>()
                .End(AccountPrefix + account, services.GetRequiredService<TimeProvider>().GetUtcNow() + LongestLogin);
        }

        await EndLoginAsync(context);
    }

    public static bool IsUser(ClaimsPrincipal user) => user.HasClaim(KindClaim, UserKind);

    // Signs the user in with the token from Identity. The cookie ends with the token and is not renewed on the way.
    internal static async Task SignInUserAsync(HttpContext context, string token, DateTimeOffset expires)
    {
        await EndAsync(context);

        var identity = new ClaimsIdentity(
            [new Claim(IdClaim, Guid.NewGuid().ToString("N")), new Claim(KindClaim, UserKind)],
            CookieAuthenticationDefaults.AuthenticationScheme);
        if (AccountKey(token) is { } account)
        {
            identity.AddClaim(new Claim(AccountClaim, account));
        }

        var latest = context.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow() + LongestLogin;
        var properties = new AuthenticationProperties
        {
            IsPersistent = false,
            AllowRefresh = false,
            ExpiresUtc = expires < latest ? expires : latest,
        };
        properties.StoreTokens([new AuthenticationToken { Name = TokenName, Value = token }]);
        await context.SignInAsync(new ClaimsPrincipal(identity), properties);
    }

    // Remembers a login as ended until its token would have run out. A guest session has nothing to remember.
    private static async Task EndAsync(HttpContext context)
    {
        if (!IsUser(context.User) || context.User.FindFirstValue(IdClaim) is not { } id)
        {
            return;
        }

        var result = await context.AuthenticateAsync();
        var until = result.Properties?.ExpiresUtc
            ?? context.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow().AddHours(8);
        context.RequestServices.GetRequiredService<EndedSessions>().End(id, until);
    }

    // Tells the client whose login this is, so it never shows one account's unsent drafts to another. A hash of the
    // token's sub: the same for every login of an account, and nothing the client could do more with. The token comes
    // straight from Identity, so its payload needs no check here.
    internal static string? AccountKey(string token)
    {
        var parts = token.Split('.');
        if (parts.Length != 3)
        {
            return null;
        }

        try
        {
            using var payload = JsonDocument.Parse(Base64Url.DecodeFromChars(parts[1]));
            return payload.RootElement.TryGetProperty("sub", out var sub) && sub.GetString() is { Length: > 0 } subject
                ? Base64Url.EncodeToString(SHA256.HashData(Encoding.UTF8.GetBytes("edvaniq-account:" + subject)))
                : null;
        }
        catch (Exception exception) when (exception is FormatException or JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    private static Task Refuse(RedirectContext<CookieAuthenticationOptions> context, int status)
    {
        var path = context.Request.Path;
        if (path.StartsWithSegments("/api") || path.StartsWithSegments("/session"))
        {
            context.Response.StatusCode = status;
            return Task.CompletedTask;
        }

        // A guest session on a page gets the login too. The way back is always a path of this site.
        var back = context.Request.PathBase + path + context.Request.QueryString;
        context.Response.Redirect(LoginPage + "?returnUrl=" + Uri.EscapeDataString(back));
        return Task.CompletedTask;
    }
}

// Logins that were ended, each until its token would have run out, and deleted accounts. Only logins get here, and those are limited per
// client address and per account, so the list stays small. It still never holds more than Limit, the next to run out
// goes first. In memory only: after a restart a copy of an ended cookie works again until its token runs out.
internal sealed class EndedSessions(TimeProvider time)
{
    public const int Limit = 10_000;

    private readonly Lock gate = new();
    private readonly Dictionary<string, DateTimeOffset> ended = [];

    public int Count
    {
        get
        {
            lock (gate)
            {
                return ended.Count;
            }
        }
    }

    public void End(string id, DateTimeOffset until)
    {
        lock (gate)
        {
            var now = time.GetUtcNow();
            foreach (var (key, end) in ended)
            {
                if (end <= now)
                {
                    ended.Remove(key);
                }
            }

            if (ended.Count >= Limit && !ended.ContainsKey(id))
            {
                ended.Remove(ended.MinBy(entry => entry.Value).Key);
            }

            ended[id] = until;
        }
    }

    public bool HasEnded(string id)
    {
        lock (gate)
        {
            return ended.TryGetValue(id, out var until) && time.GetUtcNow() < until;
        }
    }
}

// The section Login. How many logins a client address may try in a minute, right or wrong, before the web host answers
// 429 itself. Identity adds its own limit per account.
internal sealed class LoginOptions
{
    public const string Section = "Login";

    public int PerClientPerMinute { get; set; }

    // Registrations (#249) a client address may send in an hour.
    public int RegistrationsPerClientPerHour { get; set; }

    // Confirmation links (#250) a client address may try in a minute.
    public int ConfirmationsPerClientPerMinute { get; set; }

    // New confirmation links a client address may ask for in ten minutes. Identity limits them per account too.
    public int ResendsPerClientPer10Minutes { get; set; }

    // Reads of the versions of the legal texts (#261) a client address may make in a minute.
    public int LegalVersionsPerClientPerMinute { get; set; }

    // Reset mails a client address may ask for in ten minutes (#253)
    public int ResetsPerClientPer10Minutes { get; set; }

    // Reset links a client address may try in a minute.
    public int ResetCompletionsPerClientPerMinute { get; set; }
}

internal static class LoginLimit
{
    // The limits of the account routes without login (#249, #250). A route of the section ReverseProxy names its limit
    // as RateLimiterPolicy.
    public const string RegistrationPolicy = "registration";
    public const string ConfirmationPolicy = "confirmation";
    public const string ResendPolicy = "confirmation-resend";
    public const string LegalVersionsPolicy = "legal-versions";
    public const string ResetPolicy = "password-reset";
    public const string ResetCompletionPolicy = "password-reset-complete";

    public const string TooManyMailsDetail =
        "Von deinem Anschluss kamen gerade zu viele Anfragen. Warte ein paar Minuten und versuch es dann noch einmal.";

    // Mail routes refuse with a sentence for the user, not a bare 429 (#267)
    private static readonly HashSet<string> MailPolicies = [RegistrationPolicy, ResendPolicy, ResetPolicy];

    public static IServiceCollection AddLoginLimit(this IServiceCollection services)
    {
        services.AddOptions<LoginOptions>()
            .BindConfiguration(LoginOptions.Section)
            .Validate(options => options.PerClientPerMinute > 0, "Login:PerClientPerMinute must be above 0.")
            .Validate(options => options.RegistrationsPerClientPerHour > 0, "Login:RegistrationsPerClientPerHour must be above 0.")
            .Validate(options => options.ConfirmationsPerClientPerMinute > 0, "Login:ConfirmationsPerClientPerMinute must be above 0.")
            .Validate(options => options.ResendsPerClientPer10Minutes > 0, "Login:ResendsPerClientPer10Minutes must be above 0.")
            .Validate(options => options.LegalVersionsPerClientPerMinute > 0, "Login:LegalVersionsPerClientPerMinute must be above 0.")
            .Validate(options => options.ResetsPerClientPer10Minutes > 0, "Login:ResetsPerClientPer10Minutes must be above 0.")
            .Validate(options => options.ResetCompletionsPerClientPerMinute > 0, "Login:ResetCompletionsPerClientPerMinute must be above 0.")
            .ValidateOnStart();

        // The client address is the browser's, behind nginx from X-Forwarded-For (Program.cs).
        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.OnRejected = async (context, _) =>
            {
                var http = context.HttpContext;
                if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var wait))
                {
                    http.Response.Headers.RetryAfter = ((int)Math.Ceiling(wait.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
                }

                if (http.GetEndpoint()?.Metadata.GetMetadata<Microsoft.AspNetCore.RateLimiting.EnableRateLimitingAttribute>()?.PolicyName is { } policy
                    && MailPolicies.Contains(policy))
                {
                    http.Response.StatusCode = StatusCodes.Status429TooManyRequests;
                    await http.RequestServices.GetRequiredService<IProblemDetailsService>().TryWriteAsync(new ProblemDetailsContext
                    {
                        HttpContext = http,
                        ProblemDetails = { Status = StatusCodes.Status429TooManyRequests, Detail = TooManyMailsDetail },
                    });
                }
            };
            PerClient(options, WebLogin.RateLimitPolicy, limits => limits.PerClientPerMinute, TimeSpan.FromMinutes(1));
            PerClient(options, RegistrationPolicy, limits => limits.RegistrationsPerClientPerHour, TimeSpan.FromHours(1));
            PerClient(options, ConfirmationPolicy, limits => limits.ConfirmationsPerClientPerMinute, TimeSpan.FromMinutes(1));
            PerClient(options, ResendPolicy, limits => limits.ResendsPerClientPer10Minutes, TimeSpan.FromMinutes(10));
            PerClient(options, LegalVersionsPolicy, limits => limits.LegalVersionsPerClientPerMinute, TimeSpan.FromMinutes(1));
            PerClient(options, ResetPolicy, limits => limits.ResetsPerClientPer10Minutes, TimeSpan.FromMinutes(10));
            PerClient(options, ResetCompletionPolicy, limits => limits.ResetCompletionsPerClientPerMinute, TimeSpan.FromMinutes(1));
        });

        return services;
    }

    private static void PerClient(Microsoft.AspNetCore.RateLimiting.RateLimiterOptions options, string policy, Func<LoginOptions, int> permits, TimeSpan window) =>
        options.AddPolicy(policy, context =>
        {
            var limits = context.RequestServices.GetRequiredService<Microsoft.Extensions.Options.IOptions<LoginOptions>>().Value;
            return RateLimitPartition.GetFixedWindowLimiter(
                policy + ":" + context.Connection.RemoteIpAddress,
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = permits(limits),
                    Window = window,
                    QueueLimit = 0,
                });
        });
}

// The answer of GET /session/user.
internal sealed record SessionUser(string Account);