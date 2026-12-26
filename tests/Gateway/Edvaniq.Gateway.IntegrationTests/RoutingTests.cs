using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

using Edvaniq.Testing;

using Microsoft.Extensions.DependencyInjection;

using Yarp.ReverseProxy;

namespace Edvaniq.Gateway.IntegrationTests;

// The gateway forwards /planning/... to Planning and answers everything else itself, with a problem instead of a
// bare status.
public sealed class RoutingTests
{
    private static readonly string Token = TestTokens.Create("alice");

    // Every active service has its own prefix, which the gateway cuts off. The token arrives as the caller sent it.
    [Theory]
    [InlineData("planning")]
    [InlineData("content")]
    [InlineData("knowledge")]
    [InlineData("assessment")]
    [InlineData("flashcards")]
    [InlineData("learningengine")]
    public async Task ServiceRoute_ReachesItsService_WithoutPrefix_WithTheToken(string service)
    {
        await using var stub = await StubService.StartAsync($"{service}-stub");
        await using var gateway = new GatewayFactory(
            "http://127.0.0.1:9", services: new Dictionary<string, string> { [service] = stub.Address });
        using var client = gateway.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token);

        using var response = await client.GetAsync($"/{service}/items/1", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var echo = await response.Content.ReadFromJsonAsync<Echo>(TestContext.Current.CancellationToken);
        Assert.Equal(new Echo($"{service}-stub", "GET", "/items/1", $"Bearer {Token}", Cookie: ""), echo);
    }

    [Fact]
    public async Task PlanningRoute_ReachesTheConfiguredTarget_WithoutPrefix()
    {
        await using var planning = await StubService.StartAsync("planning-stub");
        await using var gateway = new GatewayFactory(planning.Address);
        using var client = gateway.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token);

        using var response = await client.PostAsync("/planning/ping", content: null, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var echo = await response.Content.ReadFromJsonAsync<Echo>(TestContext.Current.CancellationToken);
        Assert.Equal(new Echo("planning-stub", "POST", "/ping", $"Bearer {Token}", Cookie: ""), echo);
    }

    // The web host gets its token from Identity through here.
    [Fact]
    public async Task IdentityTokenRoute_ReachesIdentity_WithoutPrefix()
    {
        await using var identity = await StubService.StartAsync("identity-stub");
        await using var gateway = new GatewayFactory("http://127.0.0.1:9", identityAddress: identity.Address);
        using var client = gateway.CreateClient();

        using var response = await client.PostAsync("/identity/connect/token", content: null, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var echo = await response.Content.ReadFromJsonAsync<Echo>(TestContext.Current.CancellationToken);
        Assert.Equal(new Echo("identity-stub", "POST", "/connect/token", Authorization: "", Cookie: ""), echo);
    }

    // The token arrives as the caller sent it, Identity knows the account from the subject.
    [Fact]
    public async Task IdentityPasswordRoute_ReachesIdentity_WithoutPrefix_WithTheToken()
    {
        await using var identity = await StubService.StartAsync("identity-stub");
        await using var gateway = new GatewayFactory("http://127.0.0.1:9", identityAddress: identity.Address);
        using var client = AuthorizedClient(gateway);

        using var response = await client.PostAsJsonAsync(
            "/identity/accounts/password", new { currentPassword = "a", newPassword = "b" }, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var echo = await response.Content.ReadFromJsonAsync<Echo>(TestContext.Current.CancellationToken);
        Assert.Equal(new Echo("identity-stub", "POST", "/accounts/password", $"Bearer {Token}", Cookie: ""), echo);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("not-a-token")]
    public async Task IdentityPasswordRoute_WithoutAValidToken_IsUnauthorizedProblem_AndNothingIsForwarded(string? token)
    {
        await using var identity = await StubService.StartAsync("identity-stub");
        await using var gateway = new GatewayFactory("http://127.0.0.1:9", identityAddress: identity.Address);
        using var client = gateway.CreateClient();
        if (token is not null)
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        using var response = await client.PostAsync("/identity/accounts/password", content: null, TestContext.Current.CancellationToken);

        await AssertProblemAsync(response, HttpStatusCode.Unauthorized, "This path needs a valid token.");
        Assert.Equal(0, identity.Requests);
    }

    [Fact]
    public async Task IdentityProfileRoute_ReachesIdentity_WithoutPrefix_WithTheToken()
    {
        await using var identity = await StubService.StartAsync("identity-stub");
        await using var gateway = new GatewayFactory("http://127.0.0.1:9", identityAddress: identity.Address);
        using var client = AuthorizedClient(gateway);

        using var response = await client.GetAsync("/identity/accounts/me", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var echo = await response.Content.ReadFromJsonAsync<Echo>(TestContext.Current.CancellationToken);
        Assert.Equal(new Echo("identity-stub", "GET", "/accounts/me", $"Bearer {Token}", Cookie: ""), echo);
    }

    [Fact]
    public async Task IdentityProfileRoute_WithoutAToken_IsUnauthorizedProblem_AndNothingIsForwarded()
    {
        await using var identity = await StubService.StartAsync("identity-stub");
        await using var gateway = new GatewayFactory("http://127.0.0.1:9", identityAddress: identity.Address);
        using var client = gateway.CreateClient();

        using var response = await client.GetAsync("/identity/accounts/me", TestContext.Current.CancellationToken);

        await AssertProblemAsync(response, HttpStatusCode.Unauthorized, "This path needs a valid token.");
        Assert.Equal(0, identity.Requests);
    }

    // Only the token endpoint is open to the outside. Discovery and key set are for the services, which ask Identity
    // directly.
    [Theory]
    [InlineData("GET", "/identity/connect/token")]
    [InlineData("GET", "/identity/.well-known/openid-configuration")]
    [InlineData("GET", "/identity/.well-known/jwks")]
    [InlineData("GET", "/identity/health")]
    public async Task RestOfIdentity_IsNotFoundProblem(string method, string path)
    {
        await using var identity = await StubService.StartAsync("identity-stub");
        await using var gateway = new GatewayFactory("http://127.0.0.1:9", identityAddress: identity.Address);
        using var client = gateway.CreateClient();

        using var response = await client.SendAsync(new HttpRequestMessage(new HttpMethod(method), path), TestContext.Current.CancellationToken);

        await AssertProblemAsync(response, HttpStatusCode.NotFound, "No service answers to this path.");
        Assert.Equal(0, identity.Requests);
    }

    // Internal endpoints never get past the gateway, whatever token comes along.
    [Theory]
    [InlineData("GET", "/planning/internal/deleted-users/aaaa")]
    [InlineData("GET", "/planning/Internal/deleted-users/aaaa")]
    [InlineData("GET", "/planning/%69nternal/deleted-users/aaaa")]
    [InlineData("PUT", "/planning/internal/deleted-learning-goals/8d3f2a54-1c55-4d0e-9a0b-2f6f0c9b7e11/confirmation")]
    [InlineData("GET", "/content/internal")]
    [InlineData("POST", "/content/internal/anything")]
    [InlineData("GET", "/flashcards/internal/topics/8d3f2a54-1c55-4d0e-9a0b-2f6f0c9b7e11/card-fronts")]
    public async Task InternalPath_IsNotFoundProblem_AndNothingIsForwarded(string method, string path)
    {
        await using var stub = await StubService.StartAsync("service-stub");
        await using var gateway = new GatewayFactory(
            stub.Address, services: new Dictionary<string, string> { ["content"] = stub.Address });
        using var client = AuthorizedClient(gateway);

        using var response = await client.SendAsync(new HttpRequestMessage(new HttpMethod(method), path), TestContext.Current.CancellationToken);

        await AssertProblemAsync(response, HttpStatusCode.NotFound, "No service answers to this path.");
        Assert.Equal(0, stub.Requests);
    }

    // The shell asks the web host, and the web host asks here, whether the backend answers. No service is involved.
    [Fact]
    public async Task Status_AnswersWithoutAnyService()
    {
        await using var gateway = new GatewayFactory("http://127.0.0.1:9");
        using var client = gateway.CreateClient();

        using var response = await client.GetAsync("/status", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    // A path with a dot is a case of its own: the default fallback pattern leaves out what looks like a file.
    [Theory]
    [InlineData("/nothing")]
    [InlineData("/style.css")]
    [InlineData("/planningx/ping")]
    public async Task UnknownPath_IsNotFoundProblem(string path)
    {
        await using var planning = await StubService.StartAsync("planning-stub");
        await using var gateway = new GatewayFactory(planning.Address);
        using var client = gateway.CreateClient();

        using var response = await client.GetAsync(path, TestContext.Current.CancellationToken);

        await AssertProblemAsync(response, HttpStatusCode.NotFound, "No service answers to this path.");
    }

    [Fact]
    public async Task PlanningDown_IsBadGatewayProblem()
    {
        string address;
        await using (var planning = await StubService.StartAsync("planning-stub"))
        {
            address = planning.Address;
        }

        await using var gateway = new GatewayFactory(address);
        using var client = AuthorizedClient(gateway);

        using var response = await client.PostAsync("/planning/ping", content: null, TestContext.Current.CancellationToken);

        await AssertProblemAsync(response, HttpStatusCode.BadGateway, "The service 'planning' is not reachable right now.");
    }

    [Fact]
    public async Task PlanningTooSlow_IsGatewayTimeoutProblem()
    {
        await using var planning = await StubService.StartAsync("planning-stub");
        await using var gateway = new GatewayFactory(planning.Address, planningTimeout: TimeSpan.FromMilliseconds(200));
        using var client = AuthorizedClient(gateway);

        using var response = await client.GetAsync("/planning/slow", TestContext.Current.CancellationToken);

        await AssertProblemAsync(response, HttpStatusCode.GatewayTimeout, "The service 'planning' did not answer in time.");
    }

    // A caller with the standard resilience handler waits 10 seconds per attempt. A cluster that waits longer, like the
    // 100 seconds YARP waits without a setting, never gets its 504 problem to the caller.
    [Fact]
    public void EveryCluster_GivesUpBeforeTheCaller()
    {
        using var gateway = new GatewayFactory("http://127.0.0.1:9");

        var clusters = gateway.Services.GetRequiredService<IProxyStateLookup>().GetClusters().ToList();

        Assert.NotEmpty(clusters);
        Assert.All(clusters, cluster =>
            Assert.True(cluster.Model.Config.HttpRequest?.ActivityTimeout < TimeSpan.FromSeconds(10), cluster.ClusterId));
    }

    internal static HttpClient AuthorizedClient(GatewayFactory gateway)
    {
        var client = gateway.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token);
        return client;
    }

    internal static async Task<JsonElement> AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status, string detail)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);

        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        Assert.Equal((int)status, problem.GetProperty("status").GetInt32());
        Assert.Equal(detail, problem.GetProperty("detail").GetString());
        return problem;
    }
}