using System.Net;

using Edvaniq.Client.Core;

namespace Edvaniq.Client.UnitTests;

public sealed class CallLimitTests
{
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(10);

    private readonly SlowHost host = new(_ => "{}");
    private readonly CallLimit limit = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task AFourthCall_WaitsForAPlace()
    {
        // Two clients, the places belong to the app
        using var one = host.Client(limit);
        using var other = host.Client(limit);
        var calls = new[] { one.GetAsync("/api/1", Token), other.GetAsync("/api/2", Token), one.GetAsync("/api/3", Token), other.GetAsync("/api/4", Token) };
        await UntilAsync(() => host.Asked.Length == 3);

        host.AnswerFirst();
        await UntilAsync(() => host.Asked.Length == 4);
        host.Answer(_ => true);
        await Task.WhenAll(calls).WaitAsync(Soon, Token);

        Assert.Equal(3, host.Most.Length);
    }

    [Fact]
    public async Task WaitingCalls_KeepTheirOrder()
    {
        using var client = host.Client(limit);
        string[] paths = [.. Enumerable.Range(1, 8).Select(number => $"/api/{number}")];
        var calls = paths.Select(path => client.GetAsync(path, Token)).ToArray();

        for (var next = 4; next <= paths.Length; next++)
        {
            await UntilAsync(() => host.Asked.Length == next - 1);
            host.AnswerFirst();
            await UntilAsync(() => host.Asked.Length == next);
        }

        host.Answer(_ => true);
        await Task.WhenAll(calls).WaitAsync(Soon, Token);
        Assert.Equal(paths, host.Asked);
    }

    [Theory]
    [InlineData("POST")]
    [InlineData("PUT")]
    [InlineData("PATCH")]
    [InlineData("DELETE")]
    public async Task AChange_NeverWaits(string method)
    {
        using var client = host.Client(limit);
        var calls = await TakeAllPlacesAsync(client);

        using var request = new HttpRequestMessage(new HttpMethod(method), "/api/change");
        var change = client.SendAsync(request, Token);
        await UntilAsync(() => host.Open.Contains("/api/change"));
        host.Answer(path => path == "/api/change");

        using var response = await change.WaitAsync(Soon, Token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        host.Answer(_ => true);
        await Task.WhenAll(calls).WaitAsync(Soon, Token);
    }

    [Fact]
    public async Task ACallGivenUpInTheQueue_IsNeverSent_AndTakesNoPlace()
    {
        using var client = host.Client(limit);
        var calls = await TakeAllPlacesAsync(client);
        using var gone = new CancellationTokenSource();
        var left = client.GetAsync("/api/left", gone.Token);
        var next = client.GetAsync("/api/next", Token);

        await gone.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => left.WaitAsync(Soon, Token));
        host.AnswerFirst();
        await UntilAsync(() => host.Open.Contains("/api/next"));

        host.Answer(_ => true);
        await Task.WhenAll([.. calls, next]).WaitAsync(Soon, Token);
        Assert.DoesNotContain("/api/left", host.Asked);
    }

    [Fact]
    public async Task ACallGivenUpOnItsWay_FreesItsPlace()
    {
        using var client = host.Client(limit);
        using var gone = new CancellationTokenSource();
        var left = Enumerable.Range(1, 3).Select(number => client.GetAsync($"/api/{number}", gone.Token)).ToArray();
        await UntilAsync(() => host.Open.Length == 3);
        var next = client.GetAsync("/api/next", Token);

        await gone.CancelAsync();
        host.Answer(path => path == "/api/next");

        using var response = await next.WaitAsync(Soon, Token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        foreach (var call in left)
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call);
        }
    }

    [Fact]
    public async Task AFailedCall_FreesItsPlace()
    {
        using var client = new HttpClient(new CallLimitHandler(limit) { InnerHandler = new Offline() }) { BaseAddress = new Uri("https://edvaniq.test/") };

        for (var call = 0; call < 5; call++)
        {
            await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync("/api/plan", Token).WaitAsync(Soon, Token));
        }
    }

    // Two rounds hang until their own timeout, the call behind them has waited twice as long
    [Fact]
    public async Task TheWait_DoesNotCountForTheTimeout()
    {
        using var client = host.Client(limit, TimeSpan.FromSeconds(1));
        host.Answer(path => path == "/api/next");
        var hanging = Enumerable.Range(1, 6).Select(number => client.GetAsync($"/api/{number}", Token)).ToArray();

        using var response = await client.GetAsync("/api/next", Token).WaitAsync(Soon, Token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        foreach (var call in hanging)
        {
            await Assert.ThrowsAsync<TaskCanceledException>(() => call);
        }
    }

    // Headers alone are no answer
    [Fact]
    public async Task ABodyThatNeverEnds_RunsIntoTheTimeout()
    {
        using var client = new HttpClient(new CallLimitHandler(limit, TimeSpan.FromMilliseconds(200)) { InnerHandler = new Endless() })
        {
            BaseAddress = new Uri("https://edvaniq.test/"),
            Timeout = Timeout.InfiniteTimeSpan,
        };

        for (var call = 0; call < 4; call++)
        {
            await Assert.ThrowsAsync<TaskCanceledException>(() => client.GetAsync("/api/plan", Token).WaitAsync(Soon, Token));
        }
    }

    private async Task<Task<HttpResponseMessage>[]> TakeAllPlacesAsync(HttpClient client)
    {
        var calls = Enumerable.Range(1, CallLimit.AtOnce).Select(number => client.GetAsync($"/api/{number}", Token)).ToArray();
        await UntilAsync(() => host.Open.Length == CallLimit.AtOnce);
        return calls;
    }

    private static async Task UntilAsync(Func<bool> done)
    {
        using var late = CancellationTokenSource.CreateLinkedTokenSource(Token);
        late.CancelAfter(Soon);
        while (!done())
        {
            await Task.Delay(10, late.Token);
        }
    }

    private sealed class Offline : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new HttpRequestException("offline");
    }

    private sealed class Endless : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new EndlessContent() });
    }

    private sealed class EndlessContent : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => Task.Delay(Timeout.Infinite, Token);

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken) =>
            Task.Delay(Timeout.Infinite, cancellationToken);

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }
}