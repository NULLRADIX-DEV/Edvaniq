using System.Globalization;

using Edvaniq.Services.Assessment.Application;
using Edvaniq.Services.Assessment.Domain;
using Edvaniq.Services.Assessment.Infrastructure;

namespace Edvaniq.Services.Assessment.Api;

// The operator's reports command, never prints whose question it is (#477)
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
            await error.WriteLineAsync("Usage: reports list, reports release <id> or reports delete <id>, the id of the question as a GUID.");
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

            var done = args[1] == "release"
                ? await reports.ReleaseAsync(id, CancellationToken.None) switch
                {
                    ReleaseResult.Released => "released",
                    ReleaseResult.SentAgain => "already released, sent again",
                    _ => null,
                }
                : await reports.DeleteAsync(id, CancellationToken.None) ? "deleted" : null;
            if (done is not null)
            {
                await output.WriteLineAsync($"{done} {id:D}");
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
                $"question {report.QuestionId:D} flagged {report.FlaggedAt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)} UTC, reason: {Name(report.Reason)}");
            await output.WriteLineAsync($"  {Line(report.Text)}");
            foreach (var (index, option) in report.Options.Index())
            {
                await output.WriteLineAsync($"  [{(report.RightOptions.Contains(index) ? 'x' : ' ')}] {Line(option)}");
            }

            await output.WriteLineAsync($"  explanation: {Line(report.Explanation)}");
            await output.WriteLineAsync($"  made by: {Line(report.ModelId)}, {Line(report.PromptVersion)}");
        }
    }

    // Generated text must not steer the operator's terminal.
    private static string Line(string text) =>
        string.Concat(text.Select(character => char.IsControl(character) ? ' ' : character));

    private static string Name(ReportReason? reason) => reason switch
    {
        ReportReason.Wrong => "wrong",
        ReportReason.Inappropriate => "inappropriate",
        _ => "not given",
    };

    [LoggerMessage(Level = LogLevel.Critical, Message = "The reports command failed")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}