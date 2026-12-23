using System.Net.Http.Json;
using System.Security.Cryptography;

using Edvaniq.Services.Identity.Api.Accounts;
using Edvaniq.Services.Identity.Infrastructure;
using Edvaniq.Services.Identity.Infrastructure.Mail;
using Edvaniq.Testing;

using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Edvaniq.Services.Identity.IntegrationTests;

// Identity as it runs, with a signing key and a client secret that exist only for this test run. Settings replaces
// single keys, null removes one, to see how Identity reacts to a configuration that is missing something. Without a
// connection string there is no database: a client's own token works, a login does not (IdentityDatabase).
public sealed class IdentityFactory(
    IReadOnlyDictionary<string, string?>? settings = null,
    TimeProvider? time = null,
    string? connectionString = null,
    Action<IServiceCollection>? configureServices = null)
    : WebApplicationFactory<Program>
{
    public const string Issuer = "edvaniq-identity-tests";
    public const string ClientId = "web";

    // Clients whose tokens are only for other services' internal endpoints.
    public const string InternalClientId = "content";
    public const string OtherInternalClientId = "knowledge";

    // The web app the links in mails lead to.
    public const string PublicBaseUrl = "https://app.edvaniq.test/";

    public string ClientSecret { get; } = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

    public string InternalClientSecret { get; } = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

    public string OtherInternalClientSecret { get; } = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

    // What Identity logs.
    public TestLogs Logs { get; } = new();

    // Fails the test on disposing if a password or token it saw is in the log (#265).
    public SecretWatch Secrets { get; } = new();

    public static string NewSigningKey()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return Convert.ToBase64String(key.ExportPkcs8PrivateKey());
    }

    // POST /connect/token as the web host sends it: client credentials in the form.
    public Task<HttpResponseMessage> RequestTokenAsync(
        string grantType = "client_credentials", string clientId = ClientId, string? clientSecret = null)
    {
        var form = new Dictionary<string, string>
        {
            ["grant_type"] = grantType,
            ["client_id"] = clientId,
            ["client_secret"] = clientSecret ?? ClientSecret,
        };
        return CreateClient().PostAsync("/connect/token", new FormUrlEncodedContent(form), TestContext.Current.CancellationToken);
    }

    // POST /connect/token as the web host sends it for a login: its own credentials plus the account's.
    public Task<HttpResponseMessage> LoginAsync(
        string username, string password, string clientId = ClientId, string? clientSecret = null)
    {
        var form = new Dictionary<string, string>
        {
            ["grant_type"] = "password",
            ["client_id"] = clientId,
            ["client_secret"] = clientSecret ?? ClientSecret,
            ["username"] = username,
            ["password"] = password,
        };
        return CreateClient().PostAsync("/connect/token", new FormUrlEncodedContent(form), TestContext.Current.CancellationToken);
    }

    // Sets up an account the way the operator does on the server, through the account command.
    public async Task<(int ExitCode, string Output, string Error)> SetAccountAsync(string name, string password, bool testDouble = false)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        string[] args = testDouble ? ["account", "set", name, AccountCommand.TestDoubleOption] : ["account", "set", name];
        Secrets.Watch(password);
        var exitCode = await AccountCommand.RunAsync(Services, args, new StringReader(password + "\n"), output, error);
        return (exitCode, output.ToString(), error.ToString());
    }

    public async Task<string> GetTokenAsync()
    {
        using var response = await RequestTokenAsync();
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadFromJsonAsync<Dictionary<string, object>>(TestContext.Current.CancellationToken);
        return body!["access_token"].ToString()!;
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        var defaults = new Dictionary<string, string?>
        {
            ["Tokens:Issuer"] = Issuer,
            ["Tokens:SigningKey"] = NewSigningKey(),
            [$"Tokens:Clients:{ClientId}:Secret"] = ClientSecret,
            [$"Tokens:Clients:{InternalClientId}:Secret"] = InternalClientSecret,
            [$"Tokens:Clients:{OtherInternalClientId}:Secret"] = OtherInternalClientSecret,
            ["Mail:Provider"] = "Recording",
            ["Mail:PublicBaseUrl"] = PublicBaseUrl,
            ["Mail:Dispatch"] = "false",
            ["Accounts:Sweep"] = "false",
            ["Deletion:Track"] = "false",
        };
        if (connectionString is not null)
        {
            defaults[$"ConnectionStrings:{InfrastructureExtensions.DatabaseName}"] = connectionString;
        }

        foreach (var (key, value) in settings ?? new Dictionary<string, string?>())
        {
            defaults[key] = value;
        }

        foreach (var (key, value) in defaults)
        {
            if (key.EndsWith("Secret", StringComparison.Ordinal) || key.EndsWith("SigningKey", StringComparison.Ordinal))
            {
                Secrets.Watch(value);
            }
        }

        // UseSetting with null does not remove a value, so an empty string stands for a missing one.
        foreach (var (key, value) in defaults)
        {
            builder.UseSetting(key, value ?? "");
        }

        builder.ConfigureTestServices(services =>
        {
            services.AddSingleton<ILoggerProvider>(Logs);
            services.AddSingleton<ILoggerProvider>(Secrets.Logs);
            services.AddLogging(logging => logging.AddFilter<TestLogs>(level => level >= LogLevel.Debug));
            services.AddSingleton(Secrets.Recorder());
            if (services.Any(service => service.ServiceType == typeof(RecordingMailSender)))
            {
                services.AddSingleton(provider => Secrets.Watching(provider.GetRequiredService<RecordingMailSender>()));
            }

            if (time is not null)
            {
                services.AddSingleton(time);
            }

            configureServices?.Invoke(services);
        });
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        if (Secrets.Leaks() is { Count: > 0 } leaks)
        {
            throw new InvalidOperationException(
                $"{TestContext.Current.Test?.TestDisplayName}: the log shows a secret the test handed to Identity:{Environment.NewLine}"
                + string.Join(Environment.NewLine, leaks));
        }
    }
}