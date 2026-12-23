using Edvaniq.Services.Content.Application;
using Edvaniq.Services.Content.Infrastructure;

namespace Edvaniq.Services.Content.Api;

// cards resend, run by the operator on the server. Prints numbers only, no text and no user.
internal static partial class CardCommand
{
    public const int Ok = 0;
    public const int Failed = 1;
    public const int Invalid = 2;

    public static bool Matches(string[] args) => args is ["cards", ..];

    // Program calls this only when the command runs, the web app never reads across users.
    public static void Register(IServiceCollection services) => services.AddCardResend();

    public static async Task<int> RunAsync(IServiceProvider services, string[] args, TextWriter output, TextWriter error)
    {
        if (args is not ["cards", "resend"])
        {
            await error.WriteLineAsync("Usage: cards resend");
            return Invalid;
        }

        try
        {
            using var scope = services.CreateScope();
            var result = await scope.ServiceProvider.GetRequiredService<ICardResend>().ResendAsync(CancellationToken.None);
            await output.WriteLineAsync($"cards sent: {result.Sent}, left out: {result.LeftOut}");
            return Ok;
        }
        catch (Exception exception)
        {
            LogFailed(services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(CardCommand)), exception);
            await error.WriteLineAsync("The command failed, see the log above. It can run again.");
            return Failed;
        }
    }

    [LoggerMessage(Level = LogLevel.Critical, Message = "Sending the cards again failed")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}