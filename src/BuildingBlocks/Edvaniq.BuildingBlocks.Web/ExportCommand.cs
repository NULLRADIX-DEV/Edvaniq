using Edvaniq.BuildingBlocks.Application;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Console;

namespace Edvaniq.BuildingBlocks.Web;

// The operator's export of one user, see docs/service-internals.md#daten-eines-nutzers-exportieren.
public static partial class ExportCommand
{
    public const int Ok = 0;
    public const int Failed = 1;
    public const int Invalid = 2;

    public static bool Matches(string[] args) => args is ["export", ..];

    // Standard output carries the ZIP, a log line in it would break it.
    public static void Register(IHostApplicationBuilder builder) =>
        builder.Services.Configure<ConsoleLoggerOptions>(options => options.LogToStandardErrorThreshold = LogLevel.Trace);

    public static int Run(IServiceProvider services, string[] args, Stream output, TextWriter error)
    {
        // Ids are compared byte for byte, another spelling would give an empty export.
        if (args is not ["export", var text] || !Guid.TryParse(text, out var userId))
        {
            error.WriteLine("Usage: export <user id>, the id of the account as a GUID. Writes a ZIP to standard output.");
            return Invalid;
        }

        try
        {
            using var scope = services.CreateScope();
            scope.ServiceProvider.GetRequiredService<IUserDataExport>().Write(userId.ToString("D"), output);
            output.Flush();
            return Ok;
        }
        catch (Exception exception)
        {
            LogFailed(services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(ExportCommand)), exception);
            error.WriteLine("The export failed and is incomplete, see the log above.");
            return Failed;
        }
    }

    [LoggerMessage(Level = LogLevel.Critical, Message = "The export failed")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}