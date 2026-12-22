using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;

using Edvaniq.BuildingBlocks.Application;
using Edvaniq.BuildingBlocks.Web;
using Edvaniq.Testing;

using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;

namespace Edvaniq.Services.Identity.IntegrationTests;

// The tokens from Identity pass the token check every service from the template runs, unchanged: AddTokenValidation
// with nothing but the contract from Authentication:Schemes:Bearer, as the server sets it. The service fetches the
// key from Identity itself, over its Authority.
public sealed class ServiceAcceptanceTests(IdentityDatabase database) : IClassFixture<IdentityDatabase>
{
    [Fact]
    public async Task Service_AcceptsTheToken_WithTheClientAsUser()
    {
        await using var identity = new IdentityFactory();
        await using var service = await StartServiceAsync(identity);

        using var response = await GetMeAsync(service, await identity.GetTokenAsync());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(IdentityFactory.ClientId, await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    // A login's token passes the same check unchanged, and the service sees the account as its user.
    [Fact]
    public async Task Service_AcceptsTheTokenOfALogin_WithTheAccountAsUser()
    {
        await using var identity = new IdentityFactory(connectionString: database.ConnectionString);
        await using var service = await StartServiceAsync(identity);
        var (_, output, _) = await identity.SetAccountAsync("accepted", "a long enough password");
        using var login = await identity.LoginAsync("accepted", "a long enough password");
        var body = await login.Content.ReadFromJsonAsync<Dictionary<string, object>>(TestContext.Current.CancellationToken);

        using var response = await GetMeAsync(service, body!["access_token"].ToString());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(output.Trim().Split(' ')[^1], await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    // The service also takes the issuer from Identity's discovery document. So it accepts Identity's tokens even if
    // its own ValidIssuer names someone else, as locally with dotnet-user-jwts from appsettings.Development.json.
    [Fact]
    public async Task Service_TakesTheIssuerFromIdentity()
    {
        await using var identity = new IdentityFactory();
        await using var service = await StartServiceAsync(identity, validIssuer: "dotnet-user-jwts");

        using var response = await GetMeAsync(service, await identity.GetTokenAsync());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Service_RejectsARequestWithoutToken()
    {
        await using var identity = new IdentityFactory();
        await using var service = await StartServiceAsync(identity);

        using var response = await GetMeAsync(service, token: null);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    // Issued an hour ago, so expired even with the 5 minutes .NET tolerates for clocks that run apart.
    [Fact]
    public async Task Service_RejectsAnExpiredToken()
    {
        var anHourAgo = new TestTime();
        anHourAgo.Advance(TimeSpan.FromHours(-1));
        await using var identity = new IdentityFactory(time: anHourAgo);
        await using var service = await StartServiceAsync(identity);

        using var response = await GetMeAsync(service, await identity.GetTokenAsync());

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    // Same issuer and client, but a key the service does not get from its Identity.
    [Fact]
    public async Task Service_RejectsATokenSignedWithAnotherKey()
    {
        await using var identity = new IdentityFactory();
        await using var impostor = new IdentityFactory();
        await using var service = await StartServiceAsync(identity);

        using var response = await GetMeAsync(service, await impostor.GetTokenAsync());

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    // #265: no forged token passes a service, not even one signed with HMAC and the public key
    [Theory]
    [InlineData("unsigned")]
    [InlineData("subject changed")]
    [InlineData("signed with the public key")]
    public async Task Service_RejectsAForgedToken(string forgery)
    {
        await using var identity = new IdentityFactory();
        await using var service = await StartServiceAsync(identity);
        var token = await identity.GetTokenAsync();
        var keys = await identity.CreateClient().GetFromJsonAsync<JsonElement>("/.well-known/jwks", TestContext.Current.CancellationToken);
        var key = keys.GetProperty("keys")[0];
        using var ecdsa = ECDsa.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            Q = new ECPoint { X = Base64UrlEncoder.DecodeBytes(key.GetProperty("x").GetString()), Y = Base64UrlEncoder.DecodeBytes(key.GetProperty("y").GetString()) },
        });
        var forged = forgery switch
        {
            "unsigned" => TokenForgery.Unsigned(token),
            "subject changed" => TokenForgery.WithClaim(token, "sub", "mallory"),
            _ => TokenForgery.SignedWithPublicKey(token, ecdsa.ExportSubjectPublicKeyInfo(), key.GetProperty("kid").GetString()),
        };

        using var response = await GetMeAsync(service, forged);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    // A service with the token check from BuildingBlocks.Web and GET /me like Planning. Its key requests go to
    // Identity's test server instead of over the network.
    private static Task<WebApplication> StartServiceAsync(
        IdentityFactory identity, string validIssuer = IdentityFactory.Issuer) =>
        StartServiceAsync(identity.Server.CreateHandler(), validIssuer);

    internal static async Task<WebApplication> StartServiceAsync(HttpMessageHandler identity, string validIssuer = IdentityFactory.Issuer)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.WebHost.UseSetting("Authentication:Schemes:Bearer:Authority", "http://localhost");
        builder.WebHost.UseSetting("Authentication:Schemes:Bearer:RequireHttpsMetadata", "false");
        builder.WebHost.UseSetting("Authentication:Schemes:Bearer:ValidIssuer", validIssuer);
        builder.WebHost.UseSetting("Authentication:Schemes:Bearer:ValidAudiences:0", "edvaniq-api");
        builder.AddTokenValidation();
        // Configure, not PostConfigure: the bearer's own post-configure step builds the key client from this handler.
        builder.Services.Configure<JwtBearerOptions>(
            JwtBearerDefaults.AuthenticationScheme,
            options => options.BackchannelHttpHandler = identity);

        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapGet("/me", (ICurrentUser user) => user.Id);

        await app.StartAsync(TestContext.Current.CancellationToken);
        return app;
    }

    internal static Task<HttpResponseMessage> GetMeAsync(WebApplication service, string? token)
    {
        var client = service.GetTestClient();
        if (token is not null)
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return client.GetAsync("/me", TestContext.Current.CancellationToken);
    }
}