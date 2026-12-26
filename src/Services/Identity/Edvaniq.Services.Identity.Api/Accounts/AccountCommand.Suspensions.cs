using Edvaniq.Services.Identity.Application;

namespace Edvaniq.Services.Identity.Api.Accounts;

// account suspend and account unsuspend, with the account on stdin only.
internal static partial class AccountCommand
{
    // Ends the old password with the suspension.
    public const string NewPasswordOption = "--new-password";

    private const string SuspendUsage = $"account suspend or account unsuspend [{NewPasswordOption}], with the name or email on stdin";

    private static async Task<int> SuspendAsync(
        IServiceProvider services, string[] args, TextReader input, TextWriter output, TextWriter error)
    {
        var voidPassword = args is [_, "unsuspend", NewPasswordOption];
        var login = args.Length == 2 || voidPassword ? await input.ReadLineAsync() : null;
        if (string.IsNullOrWhiteSpace(login))
        {
            await error.WriteLineAsync($"Usage: {SuspendUsage}.");
            return Invalid;
        }

        var suspends = args[1] == "suspend";
        var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(AccountCommand));
        try
        {
            using var scope = services.CreateScope();
            var suspensions = scope.ServiceProvider.GetRequiredService<Suspensions>();
            var result = suspends
                ? await suspensions.SuspendAsync(login, CancellationToken.None)
                : await suspensions.UnsuspendAsync(login, voidPassword, CancellationToken.None);
            if (result is null)
            {
                await error.WriteLineAsync("no account");
                return Unknown;
            }

            if (result.Changed)
            {
                LogSuspension(logger, string.Join(' ', args[1..]), result.AccountId);
            }

            var text = (suspends, result.Changed) switch
            {
                (true, true) => "suspended",
                (true, false) => "already suspended",
                (false, true) => "unsuspended",
                _ => "not suspended",
            };

            // Its link works during the suspension, the operator may want to withdraw it.
            await output.WriteLineAsync(suspends && result.AddressWaits ? $"{text}, a new address waits" : text);
            return Ok;
        }
        catch (Exception exception)
        {
            LogSuspensionFailed(logger, exception);
            await error.WriteLineAsync("Changing the suspension failed, see the log above.");
            return Failed;
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "The operator ran {Command} for account {AccountId}")]
    private static partial void LogSuspension(ILogger logger, string command, Guid accountId);

    [LoggerMessage(Level = LogLevel.Critical, Message = "Changing the suspension failed")]
    private static partial void LogSuspensionFailed(ILogger logger, Exception exception);
}