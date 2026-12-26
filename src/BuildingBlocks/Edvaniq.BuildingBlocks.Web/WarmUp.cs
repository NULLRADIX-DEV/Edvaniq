using System.Diagnostics;
using System.Security.Claims;

using Edvaniq.BuildingBlocks.Application;

using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Edvaniq.BuildingBlocks.Web;

// Runs once at the start. Whatever goes wrong, the service still becomes ready.
internal sealed partial class WarmUp(
    IServiceScopeFactory scopes,
    IEnumerable<WarmUpQuery> queries,
    IHttpContextAccessor accessor,
    IOptionsMonitor<JwtBearerOptions> tokens,
    IOptions<WarmUpOptions> options,
    ILogger<WarmUp> logger) : BackgroundService
{
    // Account ids are GUIDs, this can never be one.
    public const string UserId = "warm-up";

    private static readonly TimeSpan RetryKeysAfter = TimeSpan.FromMilliseconds(500);

    private readonly bool enabled = options.Value.Enabled;
    private readonly TaskCompletionSource over = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task Over => enabled ? over.Task : Task.CompletedTask;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!enabled)
        {
            return;
        }

        var settings = options.Value;
        var watch = Stopwatch.StartNew();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        limit.CancelAfter(settings.Limit);

        // On the pool, the driver blocks its thread until the database answers.
        var keysLoaded = Task.Run(() => LoadKeysAsync(limit.Token), CancellationToken.None);

        // The limit only ends the wait, right after a deploy the queries may take longer.
        var queriesRun = Task.Run(() => RunQueriesAsync(watch, stoppingToken), CancellationToken.None);

        var failures = new List<string>();
        await FinishAsync("queries", queriesRun, failures, limit.Token);

        var left = settings.Limit - watch.Elapsed;
        if (left > settings.KeysGrace)
        {
            limit.CancelAfter(settings.KeysGrace);
        }

        await FinishAsync("keys", keysLoaded, failures, limit.Token);
        if (failures.Count > 0 && !stoppingToken.IsCancellationRequested)
        {
            LogIncomplete((int)watch.Elapsed.TotalMilliseconds, string.Join(", ", failures));
        }

        over.SetResult();
    }

    // The type is enough, a message could name an address.
    private static async Task FinishAsync(string part, Task work, List<string> failures, CancellationToken limit)
    {
        try
        {
            await work.WaitAsync(limit);
        }
        catch (Exception exception)
        {
            failures.Add($"{part}: {(limit.IsCancellationRequested ? "timeout" : exception.GetType().Name)}");
        }
    }

    // Without an Authority there is nothing to fetch.
    private async Task LoadKeysAsync(CancellationToken limit)
    {
        while (tokens.Get(JwtBearerDefaults.AuthenticationScheme).ConfigurationManager is { } keys)
        {
            try
            {
                await keys.GetConfigurationAsync(limit);
                return;
            }
            catch (Exception) when (!limit.IsCancellationRequested)
            {
                await Task.Delay(RetryKeysAfter, limit);
            }
        }
    }

    // A failed query doesn't keep the others cold.
    private async Task RunQueriesAsync(Stopwatch watch, CancellationToken stoppingToken)
    {
        Exception? failure = null;
        var deletedUsers = new WarmUpQuery((services, _) =>
        {
            services.GetService<IDeletedUsers>()?.IsDeleted(UserId);
            return Task.CompletedTask;
        });
        foreach (var query in queries.Prepend(deletedUsers))
        {
            try
            {
                stoppingToken.ThrowIfCancellationRequested();
                await using var scope = scopes.CreateAsyncScope();

                // No authentication type, this user never counts as logged in.
                accessor.HttpContext = new DefaultHttpContext
                {
                    RequestServices = scope.ServiceProvider,
                    User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(CurrentUser.IdClaim, UserId)])),
                };
                await query.RunAsync(scope.ServiceProvider, stoppingToken);
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                failure ??= exception;
            }
            finally
            {
                accessor.HttpContext = null;
            }
        }

        if (failure is not null)
        {
            throw failure;
        }

        LogQueriesDone((int)watch.Elapsed.TotalMilliseconds);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Warm-up queries done after {Milliseconds} ms")]
    private partial void LogQueriesDone(int milliseconds);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Warm-up incomplete after {Milliseconds} ms ({Failures}), the first requests may be slow")]
    private partial void LogIncomplete(int milliseconds, string failures);
}