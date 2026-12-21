using System.Net;
using System.Net.Http.Json;

namespace Edvaniq.Client.Core;

public sealed class HttpPasswordReset(HttpClient http) : IPasswordReset
{
    public const string RequestPath = "api/identity/accounts/password-resets";
    public const string CompletePath = "api/identity/accounts/password-resets/complete";

    public async Task<ResendOutcome> RequestAsync(string email, CancellationToken cancellationToken = default)
    {
        try
        {
            using var response = await http.PostAsJsonAsync(RequestPath, new MailRequest(email), MailAnswerJson.Default.MailRequest, cancellationToken);
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                return new ResendOutcome(ResendResult.Limited, Note: await MailAnswer.DetailAsync(response, cancellationToken));
            }

            if (!response.IsSuccessStatusCode)
            {
                return new ResendOutcome(ResendResult.Unavailable);
            }

            var answer = await MailAnswer.ReadAsync(response, cancellationToken);
            return new ResendOutcome(ResendResult.Sent, answer.MailDelayed, answer.Note);
        }
        catch (HttpRequestException)
        {
            return new ResendOutcome(ResendResult.Unavailable);
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new ResendOutcome(ResendResult.Unavailable);
        }
    }

    public async Task<ResetOutcome> CompleteAsync(string token, string password, CancellationToken cancellationToken = default)
    {
        try
        {
            using var response = await http.PostAsJsonAsync(
                CompletePath, new ResetRequest(token, password), MailAnswerJson.Default.ResetRequest, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return new ResetOutcome(ResetResult.Done);
            }

            // Identity sends no detail here: our own neutral text, never a wait.
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                return new ResetOutcome(ResetResult.Limited);
            }

            var refusal = await MailAnswer.RefusalAsync(response, cancellationToken);
            var result = (response.StatusCode, refusal?.Code) switch
            {
                (HttpStatusCode.BadRequest, "password_rules") => ResetResult.PasswordRules,
                (HttpStatusCode.BadRequest, "token_expired") => ResetResult.Expired,
                (HttpStatusCode.BadRequest, "token_used") => ResetResult.Used,
                (HttpStatusCode.BadRequest, "token_invalid") => ResetResult.Invalid,
                _ => ResetResult.Unavailable,
            };
            return result == ResetResult.Unavailable
                ? new ResetOutcome(result, TraceId: ProblemTrace.Check(refusal?.TraceId))
                : new ResetOutcome(result, ProblemTitle.Sentence(refusal?.Title));
        }
        catch (HttpRequestException)
        {
            return new ResetOutcome(ResetResult.Unavailable);
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new ResetOutcome(ResetResult.Unavailable);
        }
    }
}