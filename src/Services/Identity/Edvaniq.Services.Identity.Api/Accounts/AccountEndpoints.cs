using System.Globalization;

using Edvaniq.Services.Identity.Api.Tokens;
using Edvaniq.Services.Identity.Application;

namespace Edvaniq.Services.Identity.Api.Accounts;

// Open to anyone and limited by the web host, password change, deletion and profile need a user's token
internal static class AccountEndpoints
{
    public static IEndpointRouteBuilder MapAccountEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/accounts", RegisterAsync).AllowAnonymous();
        app.MapPost("/accounts/confirmations", ConfirmAsync).AllowAnonymous();
        app.MapPost("/accounts/confirmations/resend", ResendAsync).AllowAnonymous();
        app.MapPost("/accounts/password-resets", RequestResetAsync).AllowAnonymous();
        app.MapPost("/accounts/password-resets/complete", CompleteResetAsync).AllowAnonymous();

        // With a user's token the account comes from its subject, never from the request.
        app.MapPost("/accounts/password", ChangePasswordAsync).RequireAuthorization(UserTokenCheck.Policy);

        app.MapPost("/accounts/deletion", DeleteAsync).RequireAuthorization(UserTokenCheck.Policy);

        // Only the name the app shows its own user, nothing else about the account.
        app.MapGet("/accounts/me", ProfileAsync).RequireAuthorization(UserTokenCheck.Policy);

        // The versions a registration has to agree to (#261). The same for everyone and rarely new, so caches may keep
        // it a few minutes.
        app.MapGet("/legal-versions", (HttpContext context, LegalVersions legal) =>
        {
            context.Response.Headers.CacheControl = "public, max-age=300";
            return TypedResults.Ok(new LegalVersionsAnswer(legal.Terms, legal.Privacy));
        }).AllowAnonymous();

        return app;
    }

    private static async Task<IResult> RegisterAsync(RegistrationBody? body, Registration registration, CancellationToken cancellationToken)
    {
        var result = await registration.RegisterAsync(
            new RegistrationRequest(
                body?.Email, body?.Password, body?.InviteCode, body?.Pseudonym, body?.BirthYear, body?.AcceptedTermsVersion, body?.AcceptedPrivacyVersion),
            cancellationToken);
        return result.Accepted
            ? TypedResults.Accepted((string?)null, new Accepted(result.MailDelayed))
            : Refused(result.Refusal!, result.Detail!);
    }

    private static async Task<IResult> ChangePasswordAsync(
        PasswordBody? body, HttpContext context, PasswordChange change, CancellationToken cancellationToken)
    {
        var accountId = UserTokenCheck.AccountOf(context.User)!.Value;
        var result = await change.ChangeAsync(accountId, body?.CurrentPassword, body?.NewPassword, cancellationToken);
        switch (result.Outcome)
        {
            case PasswordChangeOutcome.Changed:
                return TypedResults.NoContent();
            case PasswordChangeOutcome.CurrentInvalid:
                return Refused(PasswordChange.CurrentInvalidCode, result.Detail ?? PasswordChange.CurrentInvalidTitle);
            case PasswordChangeOutcome.RulesViolated:
                return Refused(PasswordPolicy.Code, result.Detail!);
            case PasswordChangeOutcome.Locked:
                return Locked(context, result.RetryAfter);
            default:
                return TypedResults.Problem(
                    statusCode: StatusCodes.Status404NotFound,
                    title: "Dieses Konto gibt es nicht mehr.",
                    extensions: new Dictionary<string, object?> { ["code"] = "account_not_found" });
        }
    }

    private static async Task<IResult> DeleteAsync(
        DeletionBody? body, HttpContext context, AccountDeletion deletion, CancellationToken cancellationToken)
    {
        var result = await deletion.DeleteOwnAsync(UserTokenCheck.AccountOf(context.User)!.Value, body?.CurrentPassword, cancellationToken);
        return result.Outcome switch
        {
            AccountDeletionOutcome.Deleted => TypedResults.NoContent(),
            AccountDeletionOutcome.TeamAccount => TypedResults.Problem(
                statusCode: StatusCodes.Status403Forbidden,
                title: AccountDeletion.TeamAccountTitle,
                extensions: new Dictionary<string, object?> { ["code"] = AccountDeletion.TeamAccountCode }),
            AccountDeletionOutcome.Locked => Locked(context, result.RetryAfter),
            _ => Refused(PasswordChange.CurrentInvalidCode, result.Detail!),
        };
    }

    private static IResult Locked(HttpContext context, TimeSpan retryAfter)
    {
        context.Response.Headers.RetryAfter = ((int)Math.Ceiling(retryAfter.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
        return TypedResults.Problem(
            statusCode: StatusCodes.Status429TooManyRequests,
            title: "Zu viele falsche Passwörter. Warte ein paar Minuten und versuch es dann noch einmal.",
            extensions: new Dictionary<string, object?> { ["code"] = "locked" });
    }

    private static async Task<IResult> ProfileAsync(HttpContext context, IAccounts accounts, CancellationToken cancellationToken)
    {
        context.Response.Headers.CacheControl = "no-store";
        var account = await accounts.FindByIdAsync(UserTokenCheck.AccountOf(context.User)!.Value, cancellationToken);
        return account is null
            ? TypedResults.Problem(
                statusCode: StatusCodes.Status404NotFound,
                title: "Dieses Konto gibt es nicht mehr.",
                extensions: new Dictionary<string, object?> { ["code"] = "account_not_found" })
            : TypedResults.Ok(new Profile(account.Pseudonym ?? account.Name ?? ""));
    }

    public static IResult Refused(string code, string title) =>
        TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, title: title, extensions: new Dictionary<string, object?> { ["code"] = code });

    private static async Task<IResult> ConfirmAsync(TokenBody? body, Confirmation confirmation, CancellationToken cancellationToken) =>
        await confirmation.ConfirmAsync(body?.Token, cancellationToken) switch
        {
            ConfirmResult.Confirmed => TypedResults.NoContent(),
            ConfirmResult.Expired => Refused("token_expired", "Dieser Link ist abgelaufen. Fordere einen neuen an."),
            ConfirmResult.ChangeExpired => Refused(
                "token_expired", "Dieser Link ist abgelaufen. Melde dich beim Edvaniq-Team, dann bekommst du einen neuen."),
            ConfirmResult.Used => Refused("token_used", "Dieser Link wurde schon benutzt oder durch einen neueren ersetzt."),
            _ => Refused("token_invalid", "Dieser Link stimmt nicht. Kopier ihn vollständig aus der Mail oder fordere einen neuen an."),
        };

    private static async Task<IResult> ResendAsync(EmailBody? body, Confirmation confirmation, CancellationToken cancellationToken) =>
        TypedResults.Accepted((string?)null, new MailRequested(await confirmation.ResendAsync(body?.Email, cancellationToken)));

    private static async Task<IResult> RequestResetAsync(EmailBody? body, PasswordReset reset, CancellationToken cancellationToken) =>
        TypedResults.Accepted((string?)null, new MailRequested(await reset.RequestAsync(body?.Email, cancellationToken)));

    // A new password also lifts the lock after failed logins (#252).
    private static async Task<IResult> CompleteResetAsync(
        ResetBody? body, PasswordReset reset, LoginLock loginLock, CancellationToken cancellationToken)
    {
        var outcome = await reset.CompleteAsync(body?.Token, body?.Password, cancellationToken);
        if (outcome.Account is not null)
        {
            loginLock.Clear(outcome.Account.Email);
        }

        return outcome.Result switch
        {
            ResetResult.Done => TypedResults.NoContent(),
            ResetResult.PasswordRules => Refused(PasswordPolicy.Code, outcome.Detail!),
            ResetResult.Expired => Refused("token_expired", "Dieser Link ist abgelaufen. Fordere einen neuen an."),
            ResetResult.Used => Refused("token_used", "Dieser Link wurde schon benutzt oder durch einen neueren ersetzt."),
            _ => Refused("token_invalid", "Dieser Link stimmt nicht. Kopier ihn vollständig aus der Mail oder fordere einen neuen an."),
        };
    }

    // A team account has no pseudonym and shows its name.
    private sealed record Profile(string Name);

    private sealed record ResetBody(string? Token, string? Password);

    private sealed record LegalVersionsAnswer(string TermsVersion, string PrivacyVersion);

    private sealed record PasswordBody(string? CurrentPassword, string? NewPassword);

    private sealed record DeletionBody(string? CurrentPassword);

    private sealed record TokenBody(string? Token);

    private sealed record EmailBody(string? Email);

    private sealed record RegistrationBody(
        string? Email, string? Password, string? InviteCode, string? Pseudonym, int? BirthYear, string? AcceptedTermsVersion, string? AcceptedPrivacyVersion);

    // Whether the mail may come late (SystemMails.DelayedAsync), the same for a new address and a known one.
    private sealed record Accepted(bool MailDelayed);

    // Same notice for every address, also over the limits per account (#267).
    private sealed record MailRequested(bool MailDelayed)
    {
        public const string Text =
            "Wenn es ein Konto mit dieser Adresse gibt, ist eine Mail unterwegs. Kommt keine, prüf den Spam-Ordner und versuch es später noch einmal.";

        public string Notice => Text;
    }
}