using System.Globalization;

using Edvaniq.Services.Identity.Application;
using Edvaniq.Services.Identity.Domain;

namespace Edvaniq.Services.Identity.Api.Accounts;

// Nothing about the person as argument: stdin has the current address, then the new value.
internal static partial class AccountCommand
{
    private const string CorrectUsage =
        "account correct email|pseudonym|birthyear, with the current address and the new value as two lines on stdin";

    private static async Task<int> CorrectAsync(
        IServiceProvider services, string[] args, TextReader input, TextWriter output, TextWriter error)
    {
        if (args is not ["account", "correct", "email" or "pseudonym" or "birthyear"])
        {
            await error.WriteLineAsync($"Usage: {CorrectUsage}.");
            return Invalid;
        }

        var field = args[2];
        var login = await input.ReadLineAsync();
        var value = await input.ReadLineAsync();
        if (string.IsNullOrWhiteSpace(login) || string.IsNullOrWhiteSpace(value))
        {
            await error.WriteLineAsync($"Usage: {CorrectUsage}.");
            return Invalid;
        }

        var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(AccountCommand));
        try
        {
            using var scope = services.CreateScope();
            var correction = scope.ServiceProvider.GetRequiredService<AccountCorrection>();
            var result = field switch
            {
                "email" => await correction.CorrectEmailAsync(login, value, CancellationToken.None),
                "pseudonym" => await correction.CorrectPseudonymAsync(login, value, CancellationToken.None),
                _ => int.TryParse(value.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var year)
                    ? await correction.CorrectBirthYearAsync(login, year, CancellationToken.None)
                    : new CorrectionResult(CorrectionOutcome.Invalid),
            };
            var (exitCode, text) = Describe(field, result.Outcome);
            if (exitCode == Ok)
            {
                LogCorrected(logger, result.AccountId!.Value, field, result.Outcome);
            }

            await (exitCode == Ok ? output : error).WriteLineAsync(text);
            return exitCode;
        }
        catch (Exception exception)
        {
            LogCorrectFailed(logger, exception);
            await error.WriteLineAsync("Correcting the account failed, see the log above.");
            return Failed;
        }
    }

    private static (int ExitCode, string Text) Describe(string field, CorrectionOutcome outcome) => outcome switch
    {
        CorrectionOutcome.Corrected => (Ok, "corrected"),
        CorrectionOutcome.AwaitsConfirmation => (Ok, "waits for confirmation"),
        CorrectionOutcome.Withdrawn => (Ok, "kept, no new address waits"),
        CorrectionOutcome.AwaitsApproval => (Ok, "corrected, waits for approval"),
        CorrectionOutcome.Taken => (Unknown, "address in use"),
        CorrectionOutcome.Suspended => (Unknown, "account is suspended"),
        CorrectionOutcome.NoAccount => (Unknown, "no account"),
        CorrectionOutcome.TooYoung => (Invalid, $"Younger than {AccountProfile.MinAge}, such an account must be deleted."),
        _ => (Invalid, field switch
        {
            "email" => "This is no address a mail can reach.",
            "pseudonym" => $"The pseudonym needs {AccountProfile.PseudonymMinLength} to {AccountProfile.PseudonymMaxLength} letters, digits, spaces, dots, dashes or underscores and at least one letter.",
            _ => "This year of birth can't be right.",
        }),
    };

    [LoggerMessage(Level = LogLevel.Information, Message = "The operator corrected {Field} of account {AccountId}: {Outcome}")]
    private static partial void LogCorrected(ILogger logger, Guid accountId, string field, CorrectionOutcome outcome);

    [LoggerMessage(Level = LogLevel.Critical, Message = "Correcting the account failed")]
    private static partial void LogCorrectFailed(ILogger logger, Exception exception);
}