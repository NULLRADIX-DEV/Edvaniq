namespace Edvaniq.Services.Planning.Api;

// a review asks twice in a row, one second each
internal static class QuickQuery
{
    public static readonly TimeSpan TotalTimeout = TimeSpan.FromSeconds(1);

#pragma warning disable EXTEXP0001
    public static void AddQuickQuery<TClient, TImplementation>(this IServiceCollection services, Uri address)
        where TClient : class
        where TImplementation : class, TClient =>
        services.AddHttpClient<TClient, TImplementation>(client => client.BaseAddress = address)
            .AddHttpMessageHandler<ForwardUserToken>()
            .RemoveAllResilienceHandlers()
            .AddStandardResilienceHandler(options =>
            {
                options.TotalRequestTimeout.Timeout = TotalTimeout;
                options.AttemptTimeout.Timeout = TimeSpan.FromMilliseconds(700);
                options.Retry.MaxRetryAttempts = 1;
                options.Retry.Delay = TimeSpan.FromMilliseconds(100);
                options.CircuitBreaker.SamplingDuration = TimeSpan.FromSeconds(10);
            });
#pragma warning restore EXTEXP0001
}