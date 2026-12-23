using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;

using Edvaniq.BuildingBlocks.Application;
using Edvaniq.BuildingBlocks.Web;
using Edvaniq.Services.Identity.Application;
using Edvaniq.Testing;

using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Services.Identity.IntegrationTests;

// #535: Identity's question and the endpoint of every service, with the real token.
public sealed class DeletionConfirmationTests
{
    private const string Service = "planning";

    private static readonly string Hash = new('a', 64);

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(null, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task OnlyASweptDeletion_IsConfirmed(bool? swept, bool confirmed)
    {
        WebApplication? service = null;
        await using var identity = IdentityAsking(() => service!.GetTestServer().CreateHandler());
        await using var started = service = await StartServiceAsync(identity, swept is { } done ? new DeletedUserState(DateTime.UtcNow, done) : null);

        Assert.Equal(confirmed, await Confirmations(identity).IsConfirmedAsync(Service, Hash, Cancel));
    }

    // 404 is a release that doesn't know the endpoint yet.
    [Theory]
    [InlineData(401)]
    [InlineData(404)]
    [InlineData(503)]
    public async Task AnyOtherAnswer_IsNoConfirmation(int status)
    {
        await using var stub = await StubService.StartAsync("planning-stub");
        stub.Fail("GET", $"/internal/deleted-users/{Hash}", status);
        await using var identity = new IdentityFactory(
            new Dictionary<string, string?> { [$"Deletion:Services:{Service}"] = stub.Address },
            configureServices: services => services.AddTestResilience());

        await Assert.ThrowsAsync<HttpRequestException>(() => Confirmations(identity).IsConfirmedAsync(Service, Hash, Cancel));
        Assert.True(stub.Requests > 0);
    }

    [Fact]
    public async Task Endpoint_TakesNoOtherToken()
    {
        await using var identity = new IdentityFactory();
        await using var service = await StartServiceAsync(identity, new DeletedUserState(DateTime.UtcNow, true));
        using var ofContent = await identity.RequestTokenAsync(clientId: IdentityFactory.InternalClientId, clientSecret: identity.InternalClientSecret);
        var content = (await ofContent.Content.ReadFromJsonAsync<Dictionary<string, object>>(Cancel))!["access_token"].ToString();

        Assert.Equal(HttpStatusCode.Unauthorized, await AskAsync(service, null));
        Assert.Equal(HttpStatusCode.Unauthorized, await AskAsync(service, await identity.GetTokenAsync()));
        Assert.Equal(HttpStatusCode.Forbidden, await AskAsync(service, content));
    }

    private static IDeletionConfirmations Confirmations(IdentityFactory identity) =>
        identity.Services.GetRequiredService<IDeletionConfirmations>();

    private static IdentityFactory IdentityAsking(Func<HttpMessageHandler> service) => new(
        new Dictionary<string, string?> { [$"Deletion:Services:{Service}"] = "http://planning-api.test" },
        configureServices: services => services.AddHttpClient($"deletion-{Service}").ConfigurePrimaryHttpMessageHandler(service));

    private static async Task<HttpStatusCode> AskAsync(WebApplication service, string? token)
    {
        using var client = service.GetTestClient();
        client.DefaultRequestHeaders.Authorization = token is null ? null : new AuthenticationHeaderValue("Bearer", token);
        using var response = await client.GetAsync($"/internal/deleted-users/{Hash}", Cancel);
        return response.StatusCode;
    }

    private static async Task<WebApplication> StartServiceAsync(IdentityFactory identity, DeletedUserState? state)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.WebHost.UseSetting("Authentication:Schemes:Bearer:Authority", "http://localhost");
        builder.WebHost.UseSetting("Authentication:Schemes:Bearer:RequireHttpsMetadata", "false");
        builder.WebHost.UseSetting("Authentication:Schemes:Bearer:ValidIssuer", IdentityFactory.Issuer);
        builder.WebHost.UseSetting("Authentication:Schemes:Bearer:ValidAudiences:0", "edvaniq-api");
        builder.AddTokenValidation();
        builder.AddInternalTokenValidation();
        builder.Services.AddSingleton<IDeletedUsers>(new OneDeletedUser(state));
        foreach (var scheme in new[] { JwtBearerDefaults.AuthenticationScheme, InternalTokenExtensions.Scheme })
        {
            builder.Services.Configure<JwtBearerOptions>(scheme, options => options.BackchannelHttpHandler = identity.Server.CreateHandler());
        }

        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapDeletedUserStatus();
        await app.StartAsync(Cancel);
        return app;
    }

    private sealed class OneDeletedUser(DeletedUserState? state) : IDeletedUsers
    {
        public bool IsDeleted(string userId) => false;

        public DeletedUserState? Find(string hash) => hash == Hash ? state : null;
    }
}