using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.RegularExpressions;

using Edvaniq.Testing;

using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

using Yarp.ReverseProxy.Configuration;

namespace Edvaniq.Gateway.IntegrationTests;

// #420: calls that cost AI, answers and session steps are limited per account. Over the limit the caller gets a 429
// problem with Retry-After, a normal session and a quiz sent at once after being offline stay well below.
public sealed partial class RateLimitTests
{
    // Every call of these services that changes something, with its limit or none. A new endpoint
    // there turns WriteEndpoints_AreAllListed red until it is listed here.
    public static readonly TheoryData<string, string, string, string?> WriteEndpoints = new()
    {
        { "content", "POST", "/content/documents", "ai" },
        { "content", "POST", "/content/documents/files", "ai" },
        { "content", "POST", $"/content/documents/{Guid.Empty}/retry", "ai" },
        { "content", "POST", $"/content/topics/{Guid.Empty}/summaries/short", "ai" },
        { "content", "POST", $"/content/topics/{Guid.Empty}/summaries/short/flag", "ai" },
        { "content", "POST", $"/content/topics/{Guid.Empty}/cards", "ai" },
        { "content", "POST", "/content/outlines", "ai" },
        { "content", "PUT", $"/content/outlines/{Guid.Empty}/confirmation", "ai" },
        { "content", "DELETE", $"/content/documents/{Guid.Empty}", "changes" },

        // The demo asks no AI, but each new one is three documents to analyze.
        { "content", "POST", "/content/demo", "demo" },
        { "content", "DELETE", "/content/demo", "demo" },
        { "content", "POST", "/content/demo/reset", "demo" },
        { "assessment", "POST", "/assessment/attempts", "answers" },
        { "assessment", "POST", $"/assessment/attempts/{Guid.Empty}/answer", "answers" },
        { "assessment", "POST", $"/assessment/attempts/{Guid.Empty}/card", "answers" },
        { "assessment", "POST", "/assessment/check-questions", "answers" },
        { "assessment", "POST", "/assessment/quizzes", "answers" },
        { "assessment", "POST", "/assessment/quizzes/placement", "answers" },
        { "assessment", "POST", "/assessment/quizzes/placement/questions/1/answer", "answers" },
        { "assessment", "POST", "/assessment/quizzes/placement/finish", "answers" },
        { "assessment", "POST", "/assessment/quizzes/review", "answers" },
        { "assessment", "POST", "/assessment/quizzes/weaknesses", "answers" },

        // A flag counts once per question, a repeat changes nothing.
        { "assessment", "POST", $"/assessment/questions/{Guid.Empty}/flag", "changes" },
        { "planning", "POST", "/planning/sessions", "sessions" },
        { "planning", "POST", "/planning/sessions/bonus", "sessions" },
        { "planning", "POST", $"/planning/sessions/{Guid.Empty}/abort", "sessions" },
        { "planning", "POST", $"/planning/sessions/{Guid.Empty}/complete", "sessions" },
        { "planning", "POST", $"/planning/sessions/{Guid.Empty}/advance", "sessions" },
        { "planning", "POST", $"/planning/sessions/{Guid.Empty}/activity", "sessions" },
        { "planning", "POST", $"/planning/sessions/{Guid.Empty}/review", "sessions" },

        // The guest ping of the smoke test has no user and is limited at the web host.
        { "planning", "POST", "/planning/ping", "changes" },

        // Settings a person changes now and then, nothing that costs.
        { "planning", "POST", "/planning/learning-goals/default", "changes" },
        { "planning", "POST", "/planning/learning-goals", "changes" },
        { "planning", "PUT", $"/planning/learning-goals/{Guid.Empty}", "changes" },
        { "planning", "PUT", $"/planning/learning-goals/{Guid.Empty}/completed", "changes" },
        { "planning", "DELETE", $"/planning/learning-goals/{Guid.Empty}", "changes" },
        { "planning", "PUT", "/planning/daily-budget", "changes" },
        { "planning", "POST", "/planning/examples", "changes" },

        { "knowledge", "POST", "/knowledge/topics", "changes" },
        { "knowledge", "PATCH", $"/knowledge/topics/{Guid.Empty}", "changes" },
        { "knowledge", "PUT", $"/knowledge/topics/{Guid.Empty}/hidden", "changes" },
        { "knowledge", "DELETE", $"/knowledge/topics/{Guid.Empty}/hidden", "changes" },

        { "flashcards", "POST", "/flashcards/cards", "changes" },
        { "flashcards", "POST", "/flashcards/cards/from-answer", "changes" },
        { "flashcards", "PUT", "/flashcards/cards/without-topic/topic", "changes" },
        { "flashcards", "PUT", $"/flashcards/cards/{Guid.Empty}", "changes" },
        { "flashcards", "DELETE", $"/flashcards/cards/{Guid.Empty}", "changes" },
        { "flashcards", "PUT", $"/flashcards/cards/{Guid.Empty}/suspended", "changes" },
        { "flashcards", "DELETE", $"/flashcards/cards/{Guid.Empty}/suspended", "changes" },
        { "flashcards", "POST", $"/flashcards/cards/{Guid.Empty}/reviews", "answers" },
        { "flashcards", "POST", $"/flashcards/cards/{Guid.Empty}/flag", "changes" },
        { "learningengine", "PUT", "/learningengine/self-assessments", "changes" },

        // Both check the current password.
        { "identity", "POST", "/identity/accounts/password", "password" },
        { "identity", "POST", "/identity/accounts/deletion", "password" },

        // Without a user there is no account to count for, the web host limits these.
        { "identity", "POST", "/identity/accounts", null },
        { "identity", "POST", "/identity/accounts/confirmations", null },
        { "identity", "POST", "/identity/accounts/confirmations/resend", null },
        { "identity", "POST", "/identity/accounts/password-resets", null },
        { "identity", "POST", "/identity/accounts/password-resets/complete", null },
        { "identity", "POST", "/identity/connect/token", null },
    };

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    // Only the listed limit is down to one call, or every one where none may apply.
    [Theory]
    [MemberData(nameof(WriteEndpoints))]
    public async Task Endpoint_HasItsLimit_AndReachesItsService(string service, string method, string path, string? policy)
    {
        await using var stub = await StubService.StartAsync($"{service}-stub");
        await using var gateway = Gateway(stub, permits: 1, only: policy);
        using var client = ClientFor(gateway, $"user-{Guid.NewGuid():N}");

        using var first = await SendAsync(client, method, path);
        using var second = await SendAsync(client, method, path);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var echo = await first.Content.ReadFromJsonAsync<Echo>(Cancel);
        Assert.Equal((method, path[(service.Length + 1)..]), (echo!.Method, echo.Path));
        Assert.Equal(policy is null ? HttpStatusCode.OK : HttpStatusCode.TooManyRequests, second.StatusCode);
    }

    [Fact]
    public async Task OverTheLimit_IsAProblemWithRetryAfter_OnlyForThatAccountAndKind()
    {
        await using var stub = await StubService.StartAsync("assessment-stub");
        await using var gateway = Gateway(stub, permits: 2);
        using var alice = ClientFor(gateway, $"alice-{Guid.NewGuid():N}");
        using var bob = ClientFor(gateway, $"bob-{Guid.NewGuid():N}");

        for (var call = 0; call < 2; call++)
        {
            using var allowed = await SendAsync(alice, "POST", "/assessment/attempts");
            Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        }

        using var refused = await SendAsync(alice, "POST", $"/assessment/attempts/{Guid.Empty}/answer");
        Assert.Equal(2, stub.Requests);
        using var other = await SendAsync(bob, "POST", "/assessment/attempts");
        using var session = await SendAsync(alice, "POST", "/planning/sessions");
        using var reading = await SendAsync(alice, "GET", "/assessment/question-pools");

        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        Assert.Equal("application/problem+json", refused.Content.Headers.ContentType?.MediaType);
        var problem = await refused.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>(Cancel);
        Assert.Equal((429, AccountRateLimits.TooMany), (problem.GetProperty("status").GetInt32(), problem.GetProperty("title").GetString()));
        Assert.True(problem.TryGetProperty("traceId", out _));
        Assert.InRange(refused.Headers.RetryAfter?.Delta ?? TimeSpan.Zero, TimeSpan.FromSeconds(1), TimeSpan.FromMinutes(1));
        Assert.Equal(HttpStatusCode.OK, other.StatusCode);
        Assert.NotEqual(HttpStatusCode.TooManyRequests, session.StatusCode);
        Assert.Equal(HttpStatusCode.OK, reading.StatusCode);
    }

    // With the limits of appsettings.json: a session with a 20 question quiz, the 20 answers sent again at once after the
    // connection was lost, three summaries, a new document and a retry, all within a minute.
    [Fact]
    public async Task NormalSession_AndAnOfflineQuizSentAtOnce_StayBelowTheLimits()
    {
        await using var stub = await StubService.StartAsync("stub");
        await using var gateway = Gateway(stub, permits: null);
        using var client = ClientFor(gateway, $"alice-{Guid.NewGuid():N}");
        var calls = new List<(string Method, string Path)> { ("POST", "/planning/sessions"), ("POST", "/assessment/check-questions") };
        calls.Add(("POST", "/assessment/quizzes"));
        for (var question = 0; question < 20; question++)
        {
            calls.Add(("POST", "/assessment/attempts"));
            calls.Add(("POST", $"/assessment/attempts/{Guid.NewGuid()}/answer"));
        }

        calls.AddRange(Enumerable.Repeat(("POST", $"/assessment/attempts/{Guid.Empty}/answer"), 20));
        calls.AddRange(Enumerable.Repeat(("POST", $"/planning/sessions/{Guid.Empty}/advance"), 5));
        calls.Add(("POST", $"/planning/sessions/{Guid.Empty}/complete"));
        calls.AddRange(new[] { "short", "standard", "detailed" }.Select(length => ("POST", $"/content/topics/{Guid.Empty}/summaries/{length}")));
        calls.Add(("POST", "/content/documents"));
        calls.Add(("POST", $"/content/documents/{Guid.Empty}/retry"));

        foreach (var (method, path) in calls)
        {
            using var response = await SendAsync(client, method, path);
            Assert.True(response.StatusCode == HttpStatusCode.OK, $"{method} {path}: {response.StatusCode}");
        }
    }

    // #254: ten changes of the password a minute per account, the next one is turned away without reaching Identity.
    [Fact]
    public async Task PasswordChange_IsLimitedPerAccount_ByAppsettings()
    {
        await using var identity = await StubService.StartAsync("identity-stub");
        await using var gateway = new GatewayFactory("http://127.0.0.1:9", identityAddress: identity.Address);
        using var alice = ClientFor(gateway, $"alice-{Guid.NewGuid():N}");
        using var bob = ClientFor(gateway, $"bob-{Guid.NewGuid():N}");

        for (var call = 0; call < 10; call++)
        {
            using var allowed = await SendAsync(alice, "POST", "/identity/accounts/password");
            Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        }

        using var refused = await SendAsync(alice, "POST", "/identity/accounts/password");
        using var other = await SendAsync(bob, "POST", "/identity/accounts/password");

        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        Assert.InRange(refused.Headers.RetryAfter?.Delta ?? TimeSpan.Zero, TimeSpan.FromSeconds(1), TimeSpan.FromMinutes(1));
        Assert.Equal(HttpStatusCode.OK, other.StatusCode);
        Assert.Equal(11, identity.Requests);
    }

    // #557: create, delete and reset share five a minute, reading does not count
    [Fact]
    public async Task Demo_IsLimitedPerAccount_ByAppsettings()
    {
        await using var stub = await StubService.StartAsync("content-stub");
        await using var gateway = Gateway(stub, permits: null);
        using var alice = ClientFor(gateway, $"alice-{Guid.NewGuid():N}");
        using var bob = ClientFor(gateway, $"bob-{Guid.NewGuid():N}");
        foreach (var (method, path) in new[] { ("POST", ""), ("DELETE", ""), ("POST", ""), ("POST", "/reset"), ("DELETE", "") })
        {
            using var allowed = await SendAsync(alice, method, $"/content/demo{path}");
            Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        }

        using var refused = await SendAsync(alice, "POST", "/content/demo");
        using var reading = await SendAsync(alice, "GET", "/content/demo");
        using var other = await SendAsync(bob, "POST", "/content/demo");

        Assert.Equal(
            (HttpStatusCode.TooManyRequests, HttpStatusCode.OK, HttpStatusCode.OK), (refused.StatusCode, reading.StatusCode, other.StatusCode));
    }

    // #534: one count for both ways to try the current password.
    [Fact]
    public async Task PasswordChangeAndDeletion_ShareTheirLimit()
    {
        await using var stub = await StubService.StartAsync("identity-stub");
        await using var gateway = Gateway(stub, permits: 1);
        using var client = ClientFor(gateway, $"alice-{Guid.NewGuid():N}");

        using var change = await SendAsync(client, "POST", "/identity/accounts/password");
        using var deletion = await SendAsync(client, "POST", "/identity/accounts/deletion");

        Assert.Equal(HttpStatusCode.OK, change.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, deletion.StatusCode);
    }

    // #484: a call needs a limit, only what works without a login has none. The web host limits those.
    [Fact]
    public async Task EveryRouteForUsers_HasALimit()
    {
        await using var gateway = new GatewayFactory("http://127.0.0.1:9");
        var routes = gateway.Services.GetServices<IProxyConfigProvider>().SelectMany(provider => provider.GetConfig().Routes).ToList();

        Assert.NotEmpty(routes);
        Assert.All(
            routes.Where(route => route.AuthorizationPolicy != "anonymous"),
            route => Assert.True(AccountRateLimits.Policies.Contains(route.RateLimiterPolicy), $"{route.RouteId} has no limit."));
    }

    [Theory]
    [InlineData("planning", "/planning/plan/today")]
    [InlineData("planning", "/planning/sessions/active")]
    [InlineData("content", "/content/documents")]
    [InlineData("content", "/content/demo")]
    [InlineData("content", "/content/topics/1/summaries/short")]
    [InlineData("content", "/content/topics/1/cards")]
    [InlineData("knowledge", "/knowledge/topics")]
    [InlineData("assessment", "/assessment/question-pools")]
    [InlineData("flashcards", "/flashcards/cards/1")]
    [InlineData("learningengine", "/learningengine/mastery")]
    public async Task Reads_HaveTheirOwnLimit(string service, string path)
    {
        await using var stub = await StubService.StartAsync($"{service}-stub");
        await using var gateway = Gateway(stub, permits: 1);
        using var client = ClientFor(gateway, $"alice-{Guid.NewGuid():N}");

        using var change = await SendAsync(client, "PUT", "/planning/daily-budget");
        using var first = await SendAsync(client, "GET", path);
        using var second = await SendAsync(client, "GET", path);

        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.OK), (change.StatusCode, first.StatusCode));
        Assert.Equal(path[(service.Length + 1)..], (await first.Content.ReadFromJsonAsync<Echo>(Cancel))!.Path);
        Assert.Equal(HttpStatusCode.TooManyRequests, second.StatusCode);
    }

    // With the limits of appsettings.json: three tabs ask every two seconds for a minute, and each loads six pages.
    [Fact]
    public async Task ThreeTabsThatKeepAsking_StayBelowAQuarterOfTheLimit()
    {
        await using var stub = await StubService.StartAsync("stub");
        await using var gateway = Gateway(stub, permits: null);
        using var client = ClientFor(gateway, $"alice-{Guid.NewGuid():N}");
        var limit = gateway.Services.GetRequiredService<IConfiguration>().GetValue<int>("RateLimits:reads:PermitsPerMinute");
        var calls = 3 * (30 + (6 * 3));

        for (var call = 0; call < calls; call++)
        {
            using var response = await SendAsync(client, "GET", "/content/documents");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        Assert.True(calls < limit / 4, $"{calls} calls, the limit is {limit}.");
    }

    // The guest ping of the smoke test carries the web host's own token.
    [Fact]
    public async Task CallWithoutAUser_IsNotCounted()
    {
        await using var stub = await StubService.StartAsync("planning-stub");
        await using var gateway = Gateway(stub, permits: 1);
        using var client = gateway.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.CreateForClient("web", TestTokens.Audience));

        for (var call = 0; call < 3; call++)
        {
            using var response = await SendAsync(client, "POST", "/planning/ping");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-5")]
    public void LimitBelowOne_StopsTheStart(string permits)
    {
        using var gateway = new GatewayFactory(
            "http://127.0.0.1:9", configure: builder => builder.UseSetting("RateLimits:answers:PermitsPerMinute", permits));

        var failure = StartFailure.Of<OptionsValidationException>(() => gateway.CreateClient());

        Assert.Contains("RateLimits", failure.Message, StringComparison.Ordinal);
    }

    // The table above has to know every endpoint that changes something in these services.
    [Fact]
    public void WriteEndpoints_AreAllListed()
    {
        var root = RepositoryRoot();
        foreach (var service in new[] { "content", "assessment", "planning", "knowledge", "flashcards", "learningengine", "identity" })
        {
            var name = service == "learningengine" ? "LearningEngine" : char.ToUpperInvariant(service[0]) + service[1..];
            var api = Path.Combine(root, "src", "Services", name, $"Edvaniq.Services.{name}.Api");
            var mapped = Directory.EnumerateFiles(api, "*.cs", SearchOption.AllDirectories)
                .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
                .Sum(file => WriteMapping().Count(File.ReadAllText(file)));
            var listed = WriteEndpoints.Count(row => row.Data.Item1 == service);

            Assert.True(mapped == listed, $"{name} maps {mapped} endpoints that change something, the table lists {listed}. Give the new one a limit.");
        }
    }

    private static GatewayFactory Gateway(StubService stub, int? permits, string? only = null) => new(
        stub.Address,
        identityAddress: stub.Address,
        services: new Dictionary<string, string>
        {
            ["content"] = stub.Address,
            ["assessment"] = stub.Address,
            ["knowledge"] = stub.Address,
            ["flashcards"] = stub.Address,
            ["learningengine"] = stub.Address,
        },
        configure: builder =>
        {
            if (permits is { } limit)
            {
                foreach (var policy in AccountRateLimits.Policies.Where(policy => only is null || policy == only))
                {
                    builder.UseSetting($"RateLimits:{policy}:PermitsPerMinute", limit.ToString(System.Globalization.CultureInfo.InvariantCulture));
                }
            }
        });

    private static HttpClient ClientFor(GatewayFactory gateway, string user)
    {
        var client = gateway.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Create(user));
        return client;
    }

    private static Task<HttpResponseMessage> SendAsync(HttpClient client, string method, string path) =>
        client.SendAsync(new HttpRequestMessage(new HttpMethod(method), path), Cancel);

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(directory.FullName, "Edvaniq.slnx")))
        {
            directory = directory.Parent ?? throw new InvalidOperationException("Edvaniq.slnx not found.");
        }

        return directory.FullName;
    }

    // Internal paths end at the gateway, RoutingTests holds that
    [GeneratedRegex(@"\.Map(Post|Put|Patch|Delete)\((?!""/internal/)")]
    private static partial Regex WriteMapping();
}