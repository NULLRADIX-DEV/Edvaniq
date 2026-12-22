using System.Net;
using System.Net.Http.Json;

namespace Edvaniq.Client.Core;

public sealed class HttpAccountConfirmations(HttpClient http) : IAccountConfirmations
{
    public const string ResendPath = "api/identity/accounts/confirmations/resend";
    public const string ConfirmPath = "api/identity/accounts/confirmations";

    public async Task<ResendOutcome> ResendAsync(string email, CancellationToken cancellationToken = default)
    {
        try
        {
            using var response = await http.PostAsJsonAsync(
                ResendPath, new MailRequest(email), MailAnswerJson.Default.MailRequest, cancellationToken);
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

    public async Task<ConfirmOutcome> ConfirmAsync(string token, CancellationToken cancellationToken = default)
    {
        try
        {
            using var response = await http.PostAsJsonAsync(
                ConfirmPath, new ConfirmRequest(token), MailAnswerJson.Default.ConfirmRequest, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return new ConfirmOutcome(ConfirmResult.Confirmed);
            }

            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                return new ConfirmOutcome(ConfirmResult.Limited, await MailAnswer.DetailAsync(response, cancellationToken));
            }

            var refusal = await MailAnswer.RefusalAsync(response, cancellationToken);
            var result = (response.StatusCode, refusal?.Code) switch
            {
                (HttpStatusCode.BadRequest, "token_expired") => ConfirmResult.Expired,
                (HttpStatusCode.BadRequest, "token_used") => ConfirmResult.Used,
                (HttpStatusCode.BadRequest, "token_invalid") => ConfirmResult.Invalid,
                _ => ConfirmResult.Unavailable,
            };
            return result == ConfirmResult.Unavailable
                ? new ConfirmOutcome(result, TraceId: ProblemTrace.Check(refusal?.TraceId))
                : new ConfirmOutcome(result, ProblemTitle.Sentence(refusal?.Title));
        }
        catch (HttpRequestException)
        {
            return new ConfirmOutcome(ConfirmResult.Unavailable);
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new ConfirmOutcome(ConfirmResult.Unavailable);
        }
    }
}