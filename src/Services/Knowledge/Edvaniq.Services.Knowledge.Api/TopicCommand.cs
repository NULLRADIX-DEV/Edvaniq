using Edvaniq.Services.Knowledge.Application;
using Edvaniq.Services.Knowledge.Infrastructure;

namespace Edvaniq.Services.Knowledge.Api;

// topics announce, run by the operator on the server. Prints numbers only, no text and no user.
internal static partial class TopicCommand
{
    public const int Ok = 0;
    public const int Failed = 1;
    public const int Invalid = 2;

    public static bool Matches(string[] args) => args is ["topics", ..];

    // Program calls this only when the command runs, the web app never reads across users.
    public static void Register(IServiceCollection services) => services.AddTopicAnnouncement();

    public static async Task<int> RunAsync(IServiceProvider services, string[] args, TextWriter output, TextWriter error)
    {
        if (args is not ["topics", "announce"])
        {
            await error.WriteLineAsync("Usage: topics announce");
            return Invalid;
        }

        try
        {
            using var scope = services.CreateScope();
            var result = await scope.ServiceProvider.GetRequiredService<ITopicAnnouncement>().AnnounceAllAsync(CancellationToken.None);
            await output.WriteLineAsync($"learning goals announced: {result.Announced}, left out: {result.LeftOut}");
            return Ok;
        }
        catch (Exception exception)
        {
            LogFailed(services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(TopicCommand)), exception);
            await error.WriteLineAsync("The command failed, see the log above. It can run again.");
            return Failed;
        }
    }

    [LoggerMessage(Level = LogLevel.Critical, Message = "Announcing the topics failed")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}