using System.Collections.Concurrent;

using Edvaniq.BuildingBlocks.Application;
using Edvaniq.BuildingBlocks.Web;

using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace Edvaniq.BuildingBlocks.Messaging.UnitTests;

public sealed class WarmUpTests
{
    private const string Address = "http://identity-api:8080";

    private readonly Warnings warnings = new();
    private readonly Keys keys = new();

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Service_IsReadyOnlyOnceItsQueriesAreThrough()
    {
        var release = new TaskCompletionSource();
        using var host = await StartAsync([(_, _) => release.Task]);

        var before = await IsReadyAsync(host);
        release.SetResult();

        Assert.False(before);
        await UntilReadyAsync(host);
        Assert.Equal(1, keys.Loaded);
        Assert.Empty(warnings.Messages);
    }

    [Fact]
    public async Task Queries_SeeAUserWhoNeverHasAnAccount_AndIsNotLoggedIn()
    {
        (string Id, bool? LoggedIn) seen = default;
        using var host = await StartAsync([(services, _) =>
        {
            seen = (services.GetRequiredService<ICurrentUser>().Id, services.GetRequiredService<IHttpContextAccessor>().HttpContext!.User.Identity!.IsAuthenticated);
            return Task.CompletedTask;
        }]);

        await UntilReadyAsync(host);

        Assert.Equal(("warm-up", false), seen);
        Assert.False(Guid.TryParse(seen.Id, out _));
    }

    [Fact]
    public async Task HangingQuery_MakesTheServiceReadyAfterTheLimit_WithOneWarning()
    {
        using var host = await StartAsync([(_, _) => new TaskCompletionSource().Task], limit: "00:00:00.300");

        await UntilReadyAsync(host);

        Assert.Contains("queries: timeout", Assert.Single(warnings.Messages));
    }

    [Fact]
    public async Task SlowQueries_StillFinish_AfterTheServiceIsReady()
    {
        var release = new TaskCompletionSource();
        var finished = new TaskCompletionSource();
        using var host = await StartAsync([
            (_, _) => release.Task,
            (_, cancel) =>
            {
                cancel.ThrowIfCancellationRequested();
                finished.SetResult();
                return Task.CompletedTask;
            }], limit: "00:00:00.300");
        await UntilReadyAsync(host);
        Assert.False(finished.Task.IsCompleted);

        release.SetResult();

        await finished.Task.WaitAsync(TimeSpan.FromSeconds(10), Cancel);
        Assert.True(await IsReadyAsync(host));
        Assert.Single(warnings.Messages);
    }

    [Fact]
    public async Task FailingQuery_StopsNoOther_AndTheWarningNamesOnlyItsType()
    {
        var second = false;
        using var host = await StartAsync([
            (_, _) => throw new InvalidOperationException("Server=db;Password=geheim"),
            (_, _) =>
            {
                second = true;
                return Task.CompletedTask;
            }]);

        await UntilReadyAsync(host);

        Assert.True(second);
        var warning = Assert.Single(warnings.Messages);
        Assert.Contains("queries: InvalidOperationException", warning);
        Assert.DoesNotContain("geheim", warning);
    }

    [Fact]
    public async Task MissingIdentity_HoldsTheServiceUpOnlyForTheGrace()
    {
        keys.FailuresLeft = int.MaxValue;
        using var host = await StartAsync([], limit: "00:10:00", keysGrace: "00:00:00.300");

        await UntilReadyAsync(host);

        var warning = Assert.Single(warnings.Messages);
        Assert.Contains("keys: timeout", warning);
        Assert.DoesNotContain("queries", warning);
        Assert.DoesNotContain("identity-api", warning);
    }

    [Fact]
    public async Task LateIdentity_IsAskedAgain()
    {
        keys.FailuresLeft = 1;
        using var host = await StartAsync([]);

        await UntilReadyAsync(host);

        Assert.Equal(1, keys.Loaded);
        Assert.Empty(warnings.Messages);
    }

    [Fact]
    public async Task SwitchedOff_TheServiceIsReadyAtOnce_AndNothingRuns()
    {
        var ran = false;
        using var host = await StartAsync([(_, _) =>
        {
            ran = true;
            return Task.CompletedTask;
        }], enabled: false);

        Assert.True(await IsReadyAsync(host));
        Assert.False(ran);
        Assert.Equal(0, keys.Loaded);
    }

    [Fact]
    public async Task Check_DoesNotCountForAlive()
    {
        using var host = await StartAsync([]);

        var check = Assert.Single(host.Services.GetRequiredService<IOptions<HealthCheckServiceOptions>>().Value.Registrations);

        Assert.DoesNotContain("live", check.Tags);
    }

    private async Task<IHost> StartAsync(
        IReadOnlyList<Func<IServiceProvider, CancellationToken, Task>> queries, bool enabled = true, string limit = "00:00:20", string keysGrace = "00:00:05")
    {
        var builder = Host.CreateEmptyApplicationBuilder(null);
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["WarmUp:Enabled"] = enabled.ToString(),
            ["WarmUp:Limit"] = limit,
            ["WarmUp:KeysGrace"] = keysGrace,
            ["Authentication:Schemes:Bearer:ValidIssuer"] = "tests",
            ["Authentication:Schemes:Bearer:ValidAudiences:0"] = "tests",
        });
        builder.AddTokenValidation();
        builder.AddWarmUp();
        builder.Services.PostConfigure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, options => options.ConfigurationManager = keys);
        builder.Services.AddSingleton<ILoggerProvider>(warnings);
        foreach (var query in queries)
        {
            builder.Services.AddWarmUpQuery(query);
        }

        var host = builder.Build();
        await host.StartAsync(Cancel);
        return host;
    }

    private static async Task<bool> IsReadyAsync(IHost host) =>
        (await host.Services.GetRequiredService<HealthCheckService>().CheckHealthAsync(Cancel)).Status == HealthStatus.Healthy;

    private static async Task UntilReadyAsync(IHost host)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (!await IsReadyAsync(host))
        {
            Assert.True(DateTime.UtcNow < deadline, "The service did not become ready.");
            await Task.Delay(10, Cancel);
        }
    }

    private sealed class Keys : IConfigurationManager<OpenIdConnectConfiguration>
    {
        public int FailuresLeft { get; set; }

        public int Loaded { get; private set; }

        public Task<OpenIdConnectConfiguration> GetConfigurationAsync(CancellationToken cancel)
        {
            if (FailuresLeft > 0)
            {
                FailuresLeft--;
                throw new HttpRequestException($"Connection refused ({Address})");
            }

            Loaded++;
            return Task.FromResult(new OpenIdConnectConfiguration());
        }

        public void RequestRefresh()
        {
        }
    }

    private sealed class Warnings : ILoggerProvider, ILogger
    {
        private readonly ConcurrentQueue<string> messages = new();

        public IReadOnlyList<string> Messages => [.. messages];

        // The health check logs on its own, only the warm-up counts here.
        public ILogger CreateLogger(string categoryName) =>
            categoryName.EndsWith(".WarmUp", StringComparison.Ordinal) ? this : NullLogger.Instance;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel))
            {
                messages.Enqueue($"{formatter(state, exception)} {exception}");
            }
        }

        public void Dispose()
        {
        }
    }
}