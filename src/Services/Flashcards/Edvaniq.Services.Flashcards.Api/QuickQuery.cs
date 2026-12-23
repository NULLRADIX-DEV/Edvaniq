using Edvaniq.Services.Flashcards.Infrastructure;

namespace Edvaniq.Services.Flashcards.Api;

// For answers we can do without: two seconds in all, then it goes on without them.
internal static class QuickQuery
{
#pragma warning disable EXTEXP0001
    public static void AddQuickQuery<TClient, TImplementation>(this IServiceCollection services, Uri address)
        where TClient : class
        where TImplementation : class, TClient =>
        services.AddHttpClient<TClient, TImplementation>(client => client.BaseAddress = address)
            .AddHttpMessageHandler<ForwardUserToken>()
            .RemoveAllResilienceHandlers()
            .AddStandardResilienceHandler(options =>
            {
                options.TotalRequestTimeout.Timeout = PlanningExamDates.TotalTimeout;
                options.AttemptTimeout.Timeout = TimeSpan.FromSeconds(1);
                options.Retry.MaxRetryAttempts = 1;
                options.Retry.Delay = TimeSpan.FromMilliseconds(100);
                options.CircuitBreaker.SamplingDuration = TimeSpan.FromSeconds(10);
            });
#pragma warning restore EXTEXP0001
}