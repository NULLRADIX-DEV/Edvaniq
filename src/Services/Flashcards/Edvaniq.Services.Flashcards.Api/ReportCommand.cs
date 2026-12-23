using System.Globalization;

using Edvaniq.Services.Flashcards.Application;
using Edvaniq.Services.Flashcards.Domain;
using Edvaniq.Services.Flashcards.Infrastructure;

namespace Edvaniq.Services.Flashcards.Api;

// The operator's reports command, never prints whose card it is (#477)
// Text only of generated cards the user never changed
internal static partial class ReportCommand
{
    public const int Ok = 0;
    public const int Failed = 1;
    public const int Invalid = 2;
    public const int Refused = 3;

    private const string NoReport = "no open report";

    public static bool Matches(string[] args) => args is ["reports", ..];

    // Program calls this only when the command runs, the web app never reads across users.
    public static void Register(IServiceCollection services) => services.AddReports();

    public static async Task<int> RunAsync(IServiceProvider services, string[] args, TextWriter output, TextWriter error)
    {
        var id = Guid.Empty;
        if (args is not ["reports", "list"] && !(args is ["reports", "release" or "delete", var card] && Guid.TryParse(card, out id)))
        {
            await error.WriteLineAsync("Usage: reports list, reports release <id> or reports delete <id>, the id of the card as a GUID.");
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

            var (done, text) = args[1] == "release"
                ? Said(await reports.ReleaseAsync(id, CancellationToken.None))
                : Said(await reports.DeleteAsync(id, CancellationToken.None));
            await (done ? output : error).WriteLineAsync($"{text} {id:D}");
            return done ? Ok : Refused;
        }
        catch (Exception exception)
        {
            LogFailed(services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(ReportCommand)), exception);
            await error.WriteLineAsync("The command failed, see the log above.");
            return Failed;
        }
    }

    private static (bool Done, string Text) Said(ReleaseResult result) => result switch
    {
        ReleaseResult.Released => (true, "released"),
        ReleaseResult.SentAgain => (true, "already released, sent again"),
        _ => (false, NoReport),
    };

    private static (bool Done, string Text) Said(DeleteResult result) => result switch
    {
        DeleteResult.Deleted => (true, "deleted"),
        DeleteResult.WrittenByUser => (false, "written by the user, it can only be released:"),
        _ => (false, NoReport),
    };

    private static async Task ListAsync(IReports reports, TextWriter output)
    {
        var open = await reports.ListOpenAsync(CancellationToken.None);
        await output.WriteLineAsync($"open reports: {open.Count}");
        foreach (var report in open)
        {
            var flagged = $"card {report.CardId:D} flagged {report.FlaggedAt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)} UTC, reason: {Name(report.Reason)}";
            if (report.Generated is not { } generated)
            {
                await output.WriteLineAsync($"{flagged}, written by the user, text not shown");
                continue;
            }

            await output.WriteLineAsync(flagged);
            await output.WriteLineAsync($"  front: {Line(generated.Front)}");
            await output.WriteLineAsync($"  back: {Line(generated.Back)}");
            if (generated.Explanation is { } explanation)
            {
                await output.WriteLineAsync($"  explanation: {Line(explanation)}");
            }

            await output.WriteLineAsync($"  made by: {Line(generated.ModelId)}, {Line(generated.PromptVersion)}");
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