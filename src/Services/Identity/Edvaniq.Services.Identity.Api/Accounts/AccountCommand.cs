using Edvaniq.Services.Identity.Application;

namespace Edvaniq.Services.Identity.Api.Accounts;

// The operator's account commands, see docs/tokens.md. Passwords only on stdin, never as argument.
internal static partial class AccountCommand
{
    public const int Ok = 0;
    public const int Failed = 1;
    public const int Invalid = 2;
    public const int Unknown = 3;

    // Marks the account for automated tests (docs/tokens.md). Without it, set clears the mark.
    public const string TestDoubleOption = "--test-double";

    public static bool Matches(string[] args) => args is ["account", ..];

    public static async Task<int> RunAsync(IServiceProvider services, string[] args, TextReader input, TextWriter output, TextWriter error)
    {
        if (args is ["account", "consent", var consenting])
        {
            return await ConsentAsync(services, consenting, output, error);
        }

        if (args is ["account", "approve" or "revoke" or "pending", ..])
        {
            return await ApprovalsAsync(services, args, output, error);
        }

        if (args is ["account", "correct", ..])
        {
            return await CorrectAsync(services, args, input, output, error);
        }

        if (args is ["account", "suspend" or "unsuspend", ..])
        {
            return await SuspendAsync(services, args, input, output, error);
        }

        if (args is ["account", "confirm", var email])
        {
            return await ConfirmAsync(services, email, output, error);
        }

        if (args is ["account", "id", var wanted])
        {
            return await IdAsync(services, wanted, output, error);
        }

        if (args is ["account", "delete", var deleted])
        {
            return await DeleteAsync(services, deleted, output, error);
        }

        var (name, usesTestDouble) = args switch
        {
            ["account", "set", var plain] => ((string?)plain, false),
            ["account", "set", var marked, TestDoubleOption] => (marked, true),
            _ => (null, false),
        };
        if (name is null)
        {
            await error.WriteLineAsync(
                $"Usage: account set <name> [{TestDoubleOption}], with the password on stdin, account id <name or email>, account delete <name or email>, account confirm <email>, account approve <email>, account revoke <email>, account pending, account consent <email>, {CorrectUsage}, or {SuspendUsage}.");
            return Invalid;
        }

        // One line, the newline from echo or a file is not part of the password.
        var password = (await input.ReadToEndAsync()).TrimEnd('\r', '\n');
        try
        {
            using var scope = services.CreateScope();
            var accounts = scope.ServiceProvider.GetRequiredService<AccountService>();
            var (account, created) = await accounts.SetPasswordAsync(name, password, CancellationToken.None, usesTestDouble);
            await output.WriteLineAsync(
                $"{(created ? "created" : "updated")} {account.Name} {account.Id:D}{(usesTestDouble ? " " + TestDoubleOption : "")}");
            return Ok;
        }
        catch (ArgumentException exception)
        {
            await error.WriteLineAsync(exception.Message);
            return Invalid;
        }
        catch (Exception exception)
        {
            LogFailed(services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(AccountCommand)), exception);
            await error.WriteLineAsync("Setting the account failed, see the log above.");
            return Failed;
        }
    }

    // The id every service knows the user by, for the export. Prints nothing else.
    private static async Task<int> IdAsync(IServiceProvider services, string login, TextWriter output, TextWriter error)
    {
        try
        {
            using var scope = services.CreateScope();
            var account = await scope.ServiceProvider.GetRequiredService<IAccounts>().FindByLoginAsync(login, CancellationToken.None);
            if (account is null)
            {
                await error.WriteLineAsync("no account");
                return Unknown;
            }

            await output.WriteLineAsync(account.Id.ToString("D"));
            return Ok;
        }
        catch (Exception exception)
        {
            LogIdFailed(services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(AccountCommand)), exception);
            await error.WriteLineAsync("Looking up the account failed, see the log above.");
            return Failed;
        }
    }

    [LoggerMessage(Level = LogLevel.Critical, Message = "Looking up the account failed")]
    private static partial void LogIdFailed(ILogger logger, Exception exception);

    // Deletes the account and sends UserDeleted through the outbox, the running identity-api dispatches it. Prints only
    // the name: no id, no hash. An unknown name changes nothing and is no error, so running it twice is fine.
    private static async Task<int> DeleteAsync(IServiceProvider services, string name, TextWriter output, TextWriter error)
    {
        try
        {
            using var scope = services.CreateScope();
            var deleted = await scope.ServiceProvider.GetRequiredService<AccountDeletion>().DeleteAsync(name, CancellationToken.None);
            await output.WriteLineAsync($"{(deleted ? "deleted" : "no account")} {name}");
            return Ok;
        }
        catch (Exception exception)
        {
            LogDeleteFailed(services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(AccountCommand)), exception);
            await error.WriteLineAsync("Deleting the account failed, see the log above.");
            return Failed;
        }
    }

    // For a mail that never arrives, same age rule as the link, prints nothing of the account
    private static async Task<int> ConfirmAsync(IServiceProvider services, string email, TextWriter output, TextWriter error)
    {
        try
        {
            using var scope = services.CreateScope();
            var confirmed = await scope.ServiceProvider.GetRequiredService<Confirmation>().ConfirmByOperatorAsync(email, CancellationToken.None);
            await output.WriteLineAsync(confirmed ? "confirmed" : "no account");
            return Ok;
        }
        catch (Exception exception)
        {
            LogConfirmFailed(services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(AccountCommand)), exception);
            await error.WriteLineAsync("Confirming the account failed, see the log above.");
            return Failed;
        }
    }

    [LoggerMessage(Level = LogLevel.Critical, Message = "Confirming the account failed")]
    private static partial void LogConfirmFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Critical, Message = "Setting the account failed")]
    private static partial void LogFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Critical, Message = "Deleting the account failed")]
    private static partial void LogDeleteFailed(ILogger logger, Exception exception);
}