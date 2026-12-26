using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;

using Edvaniq.BuildingBlocks.AI;
using Edvaniq.Services.Content.Domain;
using Edvaniq.Services.Content.Infrastructure;
using Edvaniq.Services.Content.Infrastructure.Ai;
using Edvaniq.Testing;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Edvaniq.Services.Content.IntegrationTests;

// #618: the worker keeps the state of the AI provider, only a test account reads it
public sealed class AiProviderTests(ServiceFactory service) : IClassFixture<ServiceFactory>, IAsyncLifetime
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        using var scope = service.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<ContentDbContext>().AiProviderChecks.ExecuteDeleteAsync(CancellationToken.None);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task Outage_ShowsAfterTheSecondRound_AndIsLoggedUntilItEnds()
    {
        var probe = new Probe();
        var logs = new TestLogs();
        var watch = Watch(probe, logs);
        Assert.Equal("Unknown", await StateAsync());

        probe.State = AiProviderState.Reachable;
        Assert.Equal(AiProviderWatch.Interval, await watch.RunOnceAsync(probe, Cancel));
        Assert.Equal("Reachable", await StateAsync());

        probe.State = AiProviderState.Unreachable;
        Assert.Equal(AiProviderWatch.Recheck, await watch.RunOnceAsync(probe, Cancel));
        Assert.Equal("Reachable", await StateAsync());
        Assert.Equal(AiProviderWatch.Interval, await watch.RunOnceAsync(probe, Cancel));
        Assert.Equal("Unreachable", await StateAsync());
        await watch.RunOnceAsync(probe, Cancel);

        probe.State = AiProviderState.Reachable;
        await watch.RunOnceAsync(probe, Cancel);
        await watch.RunOnceAsync(probe, Cancel);
        Assert.Equal("Reachable", await StateAsync());

        Assert.Equal([33983, 33983, 33984], logs.Entries.Where(entry => entry.EventId is > 33982 and < 33988).Select(entry => entry.EventId));
    }

    [Fact]
    public async Task RefusedKey_IsNoOutage()
    {
        var logs = new TestLogs();
        var probe = new Probe { State = AiProviderState.Refused };

        await Watch(probe, logs).RunOnceAsync(probe, Cancel);

        Assert.Equal("Refused", await StateAsync());
        Assert.Contains(logs.Entries, entry => entry.EventId == 33985);
    }

    [Fact]
    public async Task OldState_IsUnknown()
    {
        var probe = new Probe { State = AiProviderState.Reachable };
        await Watch(probe, new TestLogs()).RunOnceAsync(probe, Cancel);
        var old = DateTime.UtcNow - AiProviderCheck.GoodFor - TimeSpan.FromMinutes(1);
        using (var scope = service.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<ContentDbContext>().AiProviderChecks
                .ExecuteUpdateAsync(update => update.SetProperty(check => check.CheckedAt, old), Cancel);
        }

        Assert.Equal("Unknown", await StateAsync());
    }

    [Fact]
    public async Task OnlyATestAccount_FindsTheRoute_WithStateAndTimesOnly()
    {
        using var user = ClientFor(testDouble: false);
        using var refused = await user.GetAsync("/ai/provider", Cancel);
        Assert.Equal(HttpStatusCode.NotFound, refused.StatusCode);

        using var tester = ClientFor(testDouble: true);
        var answer = await tester.GetFromJsonAsync<JsonElement>("/ai/provider", Cancel);
        Assert.Equal(["state", "since", "checkedAt"], answer.EnumerateObject().Select(field => field.Name));
    }

    private AiProviderWatch Watch(Probe probe, TestLogs logs) => new(
        [probe], service.Services.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System, new LoggerFactory([logs]).CreateLogger<AiProviderWatch>());

    private async Task<string?> StateAsync()
    {
        using var client = ClientFor(testDouble: true);
        return (await client.GetFromJsonAsync<JsonElement>("/ai/provider", Cancel)).GetProperty("state").GetString();
    }

    private HttpClient ClientFor(bool testDouble)
    {
        var client = service.CreateClient();
        Claim[] claims = testDouble ? [new Claim("test_double", "true", ClaimValueTypes.Boolean)] : [];
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Create($"tester-{Guid.NewGuid():N}", claims: claims));
        return client;
    }

    private sealed class Probe : IAiProviderProbe
    {
        public AiProviderState State { get; set; }

        public Task<AiProviderState> AskAsync(CancellationToken cancellationToken) => Task.FromResult(State);
    }
}