using Edvaniq.BuildingBlocks.Application;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Edvaniq.BuildingBlocks.Web;

// Repeats deletions after a restore, see docs/service-internals.md#löschungen-nachholen.
public static partial class DeletionListCommand
{
    public const int Ok = 0;
    public const int Failed = 1;
    public const int Invalid = 2;

    public const string DryRunOption = "--dry-run";

    public static bool Matches(string[] args) => args is ["deletions", ..];

    public static async Task<int> RunAsync(IServiceProvider services, string[] args, TextReader input, TextWriter output, TextWriter error)
    {
        if (args is not (["deletions", "export"] or ["deletions", "repeat"] or ["deletions", "repeat", DryRunOption]))
        {
            await error.WriteLineAsync($"Usage: deletions export, or deletions repeat [{DryRunOption}] with the list on stdin.");
            return Invalid;
        }

        try
        {
            using var scope = services.CreateScope();
            var kinds = scope.ServiceProvider.GetServices<DeletionKind>().ToList();
            var replays = kinds.Where(kind => kind.Repeated)
                .Select(kind => (kind.Name, Replay: scope.ServiceProvider.GetRequiredKeyedService<IDeletionReplay>(kind.Name)))
                .ToList();
            if (args[1] == "export")
            {
                DeletionList.Write(output, replays.SelectMany(kind => kind.Replay.Export().Select(entry => (kind.Name, entry))));
                return Ok;
            }

            // The whole list first, nothing is deleted with half of it.
            var now = scope.ServiceProvider.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime;
            var elsewhere = kinds.Where(kind => !kind.Repeated).Select(kind => kind.Name).ToHashSet(StringComparer.Ordinal);
            var list = DeletionList.Read(
                input, (kind, key) => elsewhere.Contains(kind) || replays.Any(known => known.Name == kind && known.Replay.IsKey(key)), now);
            foreach (var (name, replay) in replays)
            {
                var entries = list.GetValueOrDefault(name, []);
                var counts = await replay.RepeatAsync(entries, dryRun: args.Length == 3, CancellationToken.None);
                await output.WriteLineAsync(
                    $"{name}: {entries.Count} listed, {counts.Deleted} {(args.Length == 3 ? "to delete" : "deleted")}, "
                    + $"{counts.WithoutChoice} without a choice");
            }

            return Ok;
        }
        catch (FormatException exception)
        {
            await error.WriteLineAsync($"{exception.Message} Nothing was deleted.");
            return Invalid;
        }
        catch (Exception exception)
        {
            LogFailed(services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(DeletionListCommand)), exception);
            await error.WriteLineAsync("The command failed halfway, see the log above. Running it again is safe.");
            return Failed;
        }
    }

    [LoggerMessage(Level = LogLevel.Critical, Message = "The deletion list failed")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}