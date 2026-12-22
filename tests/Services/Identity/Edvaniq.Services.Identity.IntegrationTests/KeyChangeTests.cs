using System.Net;

using Microsoft.AspNetCore.Builder;

namespace Edvaniq.Services.Identity.IntegrationTests;

// #246: restarts and a key change from docs/tokens.md, seen from a service that checks tokens.
public sealed class KeyChangeTests
{
    [Fact]
    public async Task RestartWithTheSameKey_KeepsTokensValid()
    {
        var key = IdentityFactory.NewSigningKey();
        await using var before = Identity(key);
        await using var after = Identity(key);
        using var address = new IdentityAddress(before);
        await using var running = await ServiceAcceptanceTests.StartServiceAsync(address);
        var token = await before.GetTokenAsync();
        await AssertStatusAsync(HttpStatusCode.OK, running, token);

        address.Current = after;
        await using var restarted = await ServiceAcceptanceTests.StartServiceAsync(address);

        await AssertStatusAsync(HttpStatusCode.OK, running, token);
        await AssertStatusAsync(HttpStatusCode.OK, restarted, token);
        await AssertStatusAsync(HttpStatusCode.OK, running, await after.GetTokenAsync());
    }

    [Fact]
    public async Task PlannedChange_RejectsNoToken()
    {
        var (oldKey, newKey) = (IdentityFactory.NewSigningKey(), IdentityFactory.NewSigningKey());
        await using var announced = Identity(oldKey, published: newKey);
        await using var switched = Identity(newKey, published: oldKey);
        await using var done = Identity(newKey);
        using var address = new IdentityAddress(announced);
        await using var service = await ServiceAcceptanceTests.StartServiceAsync(address);
        var oldToken = await announced.GetTokenAsync();
        await AssertStatusAsync(HttpStatusCode.OK, service, oldToken);

        address.Current = switched;
        await AssertStatusAsync(HttpStatusCode.OK, service, await switched.GetTokenAsync());
        await AssertStatusAsync(HttpStatusCode.OK, service, oldToken);

        address.Current = done;
        await AssertStatusAsync(HttpStatusCode.OK, service, await done.GetTokenAsync());
    }

    [Fact]
    public async Task ImmediateChange_LeavesOnlyNewTokens_AfterTheServiceRestarted()
    {
        await using var before = Identity(IdentityFactory.NewSigningKey());
        await using var after = Identity(IdentityFactory.NewSigningKey());
        var oldToken = await before.GetTokenAsync();
        using var address = new IdentityAddress(after);
        await using var restarted = await ServiceAcceptanceTests.StartServiceAsync(address);

        await AssertStatusAsync(HttpStatusCode.OK, restarted, await after.GetTokenAsync());
        await AssertStatusAsync(HttpStatusCode.Unauthorized, restarted, oldToken);
    }

    private static IdentityFactory Identity(string signingKey, string? published = null) => new(new Dictionary<string, string?>
    {
        ["Tokens:SigningKey"] = signingKey,
        ["Tokens:PreviousSigningKey"] = published,
    });

    private static async Task AssertStatusAsync(HttpStatusCode expected, WebApplication service, string token)
    {
        using var response = await ServiceAcceptanceTests.GetMeAsync(service, token);
        Assert.Equal(expected, response.StatusCode);
    }

    // The address stays, the Identity behind it is a new process after each restart.
    private sealed class IdentityAddress(IdentityFactory first) : HttpMessageHandler
    {
        public IdentityFactory Current { get; set; } = first;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            using var invoker = new HttpMessageInvoker(Current.Server.CreateHandler());
            return await invoker.SendAsync(request, cancellationToken);
        }
    }
}