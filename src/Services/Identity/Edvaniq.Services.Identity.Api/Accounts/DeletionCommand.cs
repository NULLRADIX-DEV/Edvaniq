using System.Globalization;

using Edvaniq.Services.Identity.Application;
using Edvaniq.Services.Identity.Domain;

namespace Edvaniq.Services.Identity.Api.Accounts;

// deletions list, never names the user (docs/tokens.md#stand-der-löschungen)
internal static partial class DeletionCommand
{
    public const int Ok = 0;
    public const int Failed = 1;
    public const int Invalid = 2;

    public static bool Matches(string[] args) => args is ["deletions", "list", ..];

    public static async Task<int> RunAsync(IServiceProvider services, string[] args, TextWriter output, TextWriter error)
    {
        if (args is not ["deletions", "list"])
        {
            await error.WriteLineAsync("Usage: deletions list.");
            return Invalid;
        }

        try
        {
            using var scope = services.CreateScope();
            var operations = scope.ServiceProvider.GetRequiredService<IDeletionOperations>().List();
            foreach (var operation in operations)
            {
                await WriteAsync(operation, output);
            }

            if (operations.Count == 0)
            {
                await output.WriteLineAsync("no deletions");
            }

            return Ok;
        }
        catch (Exception exception)
        {
            LogFailed(services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(DeletionCommand)), exception);
            await error.WriteLineAsync("Listing the deletions failed, see the log above.");
            return Failed;
        }
    }

    private static async Task WriteAsync(DeletionOperation operation, TextWriter output)
    {
        var state = operation.CompletedAt is { } completed ? $"done {Text(completed)}" : "open";
        var trigger = operation.Trigger switch
        {
            DeletionTrigger.User => ", by user",
            DeletionTrigger.Operator => ", by operator",
            DeletionTrigger.Retention => ", by retention",
            _ => "",
        };
        await output.WriteLineAsync($"{operation.Id:D} {state}, deleted {Text(operation.RequestedAt)}, repeats {operation.Repeats}{trigger}");
        foreach (var confirmation in operation.Confirmations.OrderBy(confirmation => confirmation.Service, StringComparer.Ordinal))
        {
            await output.WriteLineAsync(
                $"  {confirmation.Service} {(confirmation.ConfirmedAt is { } confirmed ? $"confirmed {Text(confirmed)}" : "open")}");
        }
    }

    private static string Text(DateTime time) => time.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + "Z";

    [LoggerMessage(Level = LogLevel.Critical, Message = "Listing the deletions failed")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}