namespace Edvaniq.Client.Core;

// #566: the places for reading calls, one per app and never in the web host
public sealed class CallLimit
{
    public const int AtOnce = 3;

    internal SemaphoreSlim Places { get; } = new(AtOnce, AtOnce);
}

// Sits in front of the HttpClients for /api, uploads go without it. Answers and other changes never wait.
public sealed class CallLimitHandler(CallLimit limit, TimeSpan? timeout = null) : DelegatingHandler
{
    // Starts with the place, the HttpClient itself would count the wait as well
    private readonly TimeSpan timeout = timeout ?? TimeSpan.FromSeconds(20);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.Method != HttpMethod.Get)
        {
            return await SendInTimeAsync(request, cancellationToken);
        }

        await limit.Places.WaitAsync(cancellationToken);
        try
        {
            return await SendInTimeAsync(request, cancellationToken);
        }
        finally
        {
            limit.Places.Release();
        }
    }

    // The body belongs to the call, a place is free once it has arrived
    private async Task<HttpResponseMessage> SendInTimeAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        using var ends = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        ends.CancelAfter(timeout);
        HttpResponseMessage? response = null;
        try
        {
            response = await base.SendAsync(request, ends.Token);
            await response.Content.LoadIntoBufferAsync(ends.Token);
            return response;
        }
        catch (Exception exception)
        {
            response?.Dispose();
            if (exception is OperationCanceledException and not TaskCanceledException)
            {
                // What HttpClient throws for its own timeout
                throw new TaskCanceledException(exception.Message, exception, cancellationToken);
            }

            throw;
        }
    }
}