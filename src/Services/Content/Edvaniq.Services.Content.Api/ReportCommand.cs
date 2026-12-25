using System.Globalization;

using Edvaniq.Services.Content.Application;
using Edvaniq.Services.Content.Domain;
using Edvaniq.Services.Content.Infrastructure;

namespace Edvaniq.Services.Content.Api;

// The operator's reports command, never prints whose summary it is (#474)
internal static partial class ReportCommand
{
    public const int Ok = 0;
    public const int Failed = 1;
    public const int Invalid = 2;
    public const int Refused = 3;

    public static bool Matches(string[] args) => args is ["reports", ..];

    // Program calls this only when the command runs, the web app never reads across users.
    public static void Register(IServiceCollection services) => services.AddReports();

    public static async Task<int> RunAsync(IServiceProvider services, string[] args, TextWriter output, TextWriter error)
    {
        var id = Guid.Empty;
        if (args is not ["reports", "list"] && !(args is ["reports", "release" or "delete", var text] && Guid.TryParse(text, out id)))
        {
            await error.WriteLineAsync("Usage: reports list, reports release <id> or reports delete <id>, the id of the summary as a GUID.");
            return Invalid;
        }

        try
        {
            using var scope = services.CreateScope();
            var reports = scope.ServiceProvider.GetRequiredService<IReports>();
            if (args[1] == "list")
            {
                await ListAsync(reports, output);
                return Ok;
            }

            var release = args[1] == "release";
            if (await (release ? reports.ReleaseAsync(id, CancellationToken.None) : reports.DeleteAsync(id, CancellationToken.None)))
            {
                await output.WriteLineAsync($"{(release ? "released" : "deleted")} {id:D}");
                return Ok;
            }

            await error.WriteLineAsync($"no open report {id:D}");
            return Refused;
        }
        catch (Exception exception)
        {
            LogFailed(services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(ReportCommand)), exception);
            await error.WriteLineAsync("The command failed, see the log above.");
            return Failed;
        }
    }

    private static async Task ListAsync(IReports reports, TextWriter output)
    {
        var open = await reports.ListOpenAsync(CancellationToken.None);
        await output.WriteLineAsync($"open reports: {open.Count}");
        foreach (var report in open)
        {
            await output.WriteLineAsync();
            await output.WriteLineAsync(
                $"summary {report.SummaryId:D} flagged {report.FlaggedAt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)} UTC, reason: {Name(report.Reason)}");
            await output.WriteLineAsync($"  length: {report.Length.ToString().ToLowerInvariant()}");
            foreach (var line in report.Text.Split('\n'))
            {
                await output.WriteLineAsync($"  {Line(line)}");
            }

            await output.WriteLineAsync($"  made by: {Line(report.Model)}, {Line(report.PromptVersion)}");
        }
    }

    private static string Name(ReportReason? reason) => reason switch
    {
        ReportReason.Wrong => "wrong",
        ReportReason.Inappropriate => "inappropriate",
        _ => "not given",
    };

    // Generated text must not steer the operator's terminal.
    internal static string Line(string text) =>
        string.Concat(text.Select(character => char.IsControl(character) ? ' ' : character));

    [LoggerMessage(Level = LogLevel.Critical, Message = "The reports command failed")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}