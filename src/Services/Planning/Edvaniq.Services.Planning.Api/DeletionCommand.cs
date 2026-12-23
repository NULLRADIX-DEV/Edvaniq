using System.Globalization;

using Edvaniq.Services.Planning.Application;
using Edvaniq.Services.Planning.Domain;

namespace Edvaniq.Services.Planning.Api;

// deletions list, never names the user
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
            var goals = scope.ServiceProvider.GetRequiredService<IDeletedLearningGoals>().List();
            foreach (var goal in goals)
            {
                await output.WriteLineAsync($"{goal.LearningGoalId:D} deleted {Text(goal.DeletedAt)}");
                foreach (var service in Enum.GetValues<GoalDataService>())
                {
                    var state = goal.ConfirmedAt(service) is { } confirmed ? $"confirmed {Text(confirmed)}" : "open";
                    await output.WriteLineAsync($"  {service.ToString().ToLowerInvariant()} {state}");
                }
            }

            if (goals.Count == 0)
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

    private static string Text(DateTime time) => time.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + "Z";

    [LoggerMessage(Level = LogLevel.Critical, Message = "Listing the deleted learning goals failed")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}