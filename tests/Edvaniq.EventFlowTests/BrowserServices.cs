extern alias gateway;
extern alias identity;
extern alias web;

using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;

using Edvaniq.BuildingBlocks.Messaging;
using Edvaniq.Services.Identity.Application;
using Edvaniq.Services.Identity.Infrastructure;
using Edvaniq.Services.Identity.Infrastructure.Mail;
using Edvaniq.Testing;

using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;

using Yarp.ReverseProxy.Forwarder;

namespace Edvaniq.EventFlowTests;

// The real web host, gateway and Identity, only addresses, secrets and transport are set here.
public sealed partial class BrowserServices(FlowServices flow, MySqlTestServer mysql) : IAsyncLifetime
{
    private const string Password = "Lernen-mit-Plan-2026";

    private readonly ECDsa signingKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);

    private readonly List<IAsyncDisposable> hosts = [];

    private WebApplicationFactory<identity::Program> identity = null!;

    private WebApplicationFactory<web::Edvaniq.Web.Components.App> web = null!;

    private Func<WebApplicationFactory<web::Edvaniq.Web.Components.App>> newWeb = null!;

    // Asked before every call the gateway passes on to Flashcards
    public Func<bool>? FlashcardsIsDown { get; set; }

    public async ValueTask InitializeAsync()
    {
        var clientSecret = NewSecret();
        var identitySettings = new Dictionary<string, string>
        {
            [$"ConnectionStrings:{InfrastructureExtensions.DatabaseName}"] = await mysql.CreateDatabaseAsync(InfrastructureExtensions.DatabaseName),
            ["Tokens:Issuer"] = TestTokens.Issuer,
            ["Tokens:SigningKey"] = Convert.ToBase64String(signingKey.ExportPkcs8PrivateKey()),
            ["Tokens:Clients:web:Secret"] = clientSecret,
            ["Tokens:Clients:content:Secret"] = NewSecret(),
            ["Tokens:Clients:knowledge:Secret"] = NewSecret(),
            ["Mail:Provider"] = "Recording",
            ["Mail:PublicBaseUrl"] = "https://app.edvaniq.test/",

            // they would start before the migration below made their tables
            ["Mail:Dispatch"] = "false",
            ["Accounts:Sweep"] = "false",
            ["Deletion:Track"] = "false",
        };
        var asked = new Dictionary<string, Func<HttpMessageHandler>>
        {
            ["planning"] = flow.Planning.Server.CreateHandler,
            ["content"] = flow.Content.Server.CreateHandler,
            ["knowledge"] = flow.Knowledge.Server.CreateHandler,
            ["assessment"] = flow.Assessment.Server.CreateHandler,
            ["flashcards"] = flow.Flashcards.Server.CreateHandler,
            ["learningengine"] = flow.LearningEngine.Server.CreateHandler,
        };
        foreach (var service in asked.Keys)
        {
            identitySettings[$"Deletion:Services:{service}"] = $"http://{service}-api.test";
        }

        identity = Start<identity::Program>(identitySettings, services =>
        {
            foreach (var (service, handler) in asked)
            {
                services.AddHttpClient($"deletion-{service}").ConfigurePrimaryHttpMessageHandler(handler);
            }
        });
        using (var scope = identity.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<IdentityDbContext>().Database.MigrateAsync(TestContext.Current.CancellationToken);
        }

        flow.Keys.Trust(new ECDsaSecurityKey(signingKey));

        var targets = new Dictionary<string, Func<HttpMessageHandler>>
        {
            ["identity"] = identity.Server.CreateHandler,
            ["planning"] = flow.Planning.Server.CreateHandler,
            ["content"] = flow.Content.Server.CreateHandler,
            ["knowledge"] = flow.Knowledge.Server.CreateHandler,
            ["assessment"] = flow.Assessment.Server.CreateHandler,
            ["learningengine"] = flow.LearningEngine.Server.CreateHandler,
            ["flashcards"] = () => new NotStartedYet(() => FlashcardsIsDown?.Invoke() == true, flow.Flashcards.Server.CreateHandler()),
        };
        var gatewaySettings = targets.Keys.ToDictionary(
            cluster => $"ReverseProxy:Clusters:{cluster}:Destinations:{cluster}-api:Address", cluster => $"http://{cluster}-api.test");
        gatewaySettings["Authentication:Schemes:Bearer:Authority"] = "http://identity-api.test";
        gatewaySettings["Authentication:Schemes:Bearer:RequireHttpsMetadata"] = "false";
        gatewaySettings["Authentication:Schemes:Bearer:ValidIssuer"] = TestTokens.Issuer;
        var gateway = Start<gateway::Program>(gatewaySettings, services =>
        {
            services.AddSingleton<IForwarderHttpClientFactory>(new InMemoryForwarder(targets));

            // not PostConfigure, by then the bearer has already built its key client
            services.Configure<JwtBearerOptions>(
                JwtBearerDefaults.AuthenticationScheme, options => options.BackchannelHttpHandler = identity.Server.CreateHandler());
        });

        newWeb = () => Start<web::Edvaniq.Web.Components.App>(
            new()
            {
                ["ReverseProxy:Clusters:gateway:Destinations:gateway:Address"] = "http://gateway.test",
                ["BackendToken:TokenEndpoint"] = "http://gateway.test/identity/connect/token",
                ["BackendToken:ClientSecret"] = clientSecret,
            },
            services =>
            {
                services.AddSingleton<IForwarderHttpClientFactory>(
                    new InMemoryForwarder(new Dictionary<string, Func<HttpMessageHandler>> { ["gateway"] = gateway.Server.CreateHandler }));
                services.ConfigureHttpClientDefaults(client => client.ConfigurePrimaryHttpMessageHandler(gateway.Server.CreateHandler));
            });
        web = newWeb();
    }

    public async ValueTask DisposeAsync()
    {
        flow.Keys.TrustOnlyTests();
        foreach (var host in Enumerable.Reverse(hosts))
        {
            await host.DisposeAsync();
        }

        signingKey.Dispose();
    }

    // HTTPS because the session cookie is Secure.
    public HttpClient CreateBrowser() =>
        web.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });

    // A new account, registered, confirmed and signed in
    public async Task<HttpClient> SignedInAsync(CancellationToken cancellationToken)
    {
        var browser = CreateBrowser();
        var email = $"flow-{Guid.NewGuid():N}@edvaniq.test";
        using var registered = await RegisterAsync(browser, email, await CreateInviteCodeAsync(cancellationToken), cancellationToken);
        Assert.Equal(HttpStatusCode.Accepted, registered.StatusCode);
        var token = await ConfirmationTokenAsync(email, cancellationToken);
        using var confirmed = await browser.PostAsJsonAsync("/api/identity/accounts/confirmations", new { token }, cancellationToken);
        Assert.Equal(HttpStatusCode.NoContent, confirmed.StatusCode);
        using var login = await LoginAsync(browser, email, cancellationToken);
        Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);
        return browser;
    }

    // One more web host on a real port, a process outside the test can reach it.
    public string ListenOnHttps(X509Certificate2 certificate)
    {
        var host = newWeb();
        host.UseKestrel(kestrel => kestrel.Listen(IPAddress.Loopback, 0, listen => listen.UseHttps(certificate)));
        host.StartServer();
        return host.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
    }

    // Same service as "account set --test-double".
    public async Task<string> CreateTestDoubleAsync(string name, string password, CancellationToken cancellationToken)
    {
        using var scope = identity.Services.CreateScope();
        var (account, _) = await scope.ServiceProvider.GetRequiredService<AccountService>()
            .SetPasswordAsync(name, password, cancellationToken, usesTestDouble: true);
        return account.Id.ToString("D");
    }

    // Same service as "account delete", without a broker here the event goes out by hand.
    public async Task DeleteAccountAsync(string name, CancellationToken cancellationToken)
    {
        using var scope = identity.Services.CreateScope();
        Assert.True(await scope.ServiceProvider.GetRequiredService<AccountDeletion>().DeleteAsync(name, cancellationToken));
        await SendDeletionAsync(cancellationToken);
    }

    // The user's own way, over the web host.
    public async Task DeleteOwnAccountAsync(HttpClient browser, CancellationToken cancellationToken)
    {
        using var deleted = await browser.PostAsJsonAsync("/api/identity/accounts/deletion", new { currentPassword = Password }, cancellationToken);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        await SendDeletionAsync(cancellationToken);
    }

    private async Task SendDeletionAsync(CancellationToken cancellationToken)
    {
        var waiting = Assert.Single(QueryIdentity(db => db.Set<OutboxMessage>().ToList()));
        await flow.Broker.EnsureStreamAsync(new StreamSpec(EventRoute.StreamOf("identity"), EventRoute.SubjectsOf("identity")), cancellationToken);
        await flow.Broker.PublishAsync(new OutgoingMessage(waiting.Subject, waiting.MessageId, waiting.Payload), cancellationToken);
    }

    // One round of the background job.
    public Task TrackDeletionsAsync(CancellationToken cancellationToken) =>
        identity.Services.GetRequiredService<DeletionTracker>().RunOnceAsync(cancellationToken);

    // Same service as the operator's "invite create".
    public async Task<string> CreateInviteCodeAsync(CancellationToken cancellationToken)
    {
        using var scope = identity.Services.CreateScope();
        return (await scope.ServiceProvider.GetRequiredService<InviteService>().CreateAsync(1, cancellationToken)).Single().Code;
    }

    public static Task<HttpResponseMessage> RegisterAsync(
        HttpClient browser, string email, string? inviteCode, CancellationToken cancellationToken) =>
        browser.PostAsJsonAsync(
            "/api/identity/accounts",
            new
            {
                email,
                password = Password,
                inviteCode,
                pseudonym = "Testkonto",
                birthYear = 2000,
                acceptedTermsVersion = "vorlaeufig-1",
                acceptedPrivacyVersion = "vorlaeufig-1",
            },
            cancellationToken);

    public static Task<HttpResponseMessage> LoginAsync(HttpClient browser, string email, CancellationToken cancellationToken) =>
        browser.PostAsJsonAsync("/session/login", new { name = email, password = Password }, cancellationToken);

    // Read from the mail kept in memory, nothing is sent.
    public async Task<string> ConfirmationTokenAsync(string email, CancellationToken cancellationToken)
    {
        await identity.Services.GetRequiredService<MailDispatcher>().SendDueAsync(cancellationToken);
        var mail = Assert.Single(identity.Services.GetRequiredService<RecordingMailSender>().Sent, mail => mail.To == email);
        var link = ConfirmationLink().Match(mail.Body);
        Assert.True(link.Success, "The mail has no confirmation link.");
        return Uri.UnescapeDataString(link.Groups[1].Value);
    }

    public T QueryIdentity<T>(Func<IdentityDbContext, T> query) => FlowServices.Query(identity.Services, query);

    [GeneratedRegex(@"https://app\.edvaniq\.test/konto/bestaetigen#t=(\S+)")]
    private static partial Regex ConfirmationLink();

    private static string NewSecret() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

    private WebApplicationFactory<TEntryPoint> Start<TEntryPoint>(
        Dictionary<string, string> settings, Action<IServiceCollection>? services = null)
        where TEntryPoint : class
    {
        var host = new ConfiguredHost<TEntryPoint>(settings, services);
        hosts.Add(host);
        return host;
    }

    private sealed class ConfiguredHost<TEntryPoint>(Dictionary<string, string> settings, Action<IServiceCollection>? services)
        : WebApplicationFactory<TEntryPoint>
        where TEntryPoint : class
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            foreach (var (key, value) in settings)
            {
                builder.UseSetting(key, value);
            }

            builder.ConfigureTestServices(collection => services?.Invoke(collection));
        }
    }

    // Leads YARP straight into the test servers, no ports needed.
    private sealed class InMemoryForwarder(IReadOnlyDictionary<string, Func<HttpMessageHandler>> targets) : IForwarderHttpClientFactory
    {
        public HttpMessageInvoker CreateClient(ForwarderHttpClientContext context) =>
            new(targets.TryGetValue(context.ClusterId, out var target) ? target() : new NoTarget());
    }

    private sealed class NotStartedYet(Func<bool> isDown, HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            isDown() ? throw new HttpRequestException("Connection refused.") : base.SendAsync(request, cancellationToken);
    }

    private sealed class NoTarget : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new HttpRequestException($"No test host behind {request.RequestUri}.");
    }
}