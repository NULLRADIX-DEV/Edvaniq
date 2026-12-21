using System.Net;
using System.Net.Http.Json;

namespace Edvaniq.Client.Core;

public sealed class HttpAccountConfirmations(HttpClient http) : IAccountConfirmations
{
    public const string ResendPath = "api/identity/accounts/confirmations/resend";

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
}