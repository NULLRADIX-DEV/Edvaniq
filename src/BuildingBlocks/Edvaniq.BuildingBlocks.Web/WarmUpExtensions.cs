using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;

namespace Edvaniq.BuildingBlocks.Web;

public static class WarmUpExtensions
{
    // Otherwise the first request after a deploy pays for the JIT, the EF model and the keys.
    public static TBuilder AddWarmUp<TBuilder>(this TBuilder builder) where TBuilder : IHostApplicationBuilder
    {
        builder.Services.AddOptions<WarmUpOptions>().BindConfiguration(WarmUpOptions.Section);
        builder.Services.AddSingleton<WarmUp>();
        builder.Services.AddHostedService(services => services.GetRequiredService<WarmUp>());
        builder.Services.AddHealthChecks().Add(new HealthCheckRegistration(
            "warm-up", services => new WarmUpHealthCheck(services.GetRequiredService<WarmUp>()), failureStatus: null, tags: null));
        return builder;
    }

    // Only for reads from the own database, the made-up user has no token for other services.
    public static IServiceCollection AddWarmUpQuery<TService>(this IServiceCollection services, Func<TService, CancellationToken, Task> query)
        where TService : notnull =>
        services.AddSingleton(new WarmUpQuery((scope, cancellationToken) => query(scope.GetRequiredService<TService>(), cancellationToken)));
}

internal sealed record WarmUpQuery(Func<IServiceProvider, CancellationToken, Task> RunAsync);

internal sealed class WarmUpHealthCheck(WarmUp warmUp) : IHealthCheck
{
    // Every unhealthy answer logs an error, waiting keeps them few. Docker gives up after 5 s.
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(3);

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            await warmUp.Over.WaitAsync(Wait, cancellationToken);
            return HealthCheckResult.Healthy();
        }
        catch (TimeoutException)
        {
            return HealthCheckResult.Unhealthy();
        }
    }
}