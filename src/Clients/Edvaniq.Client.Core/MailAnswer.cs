using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Edvaniq.Client.Core;

// The host's answer to a mail request, the same for every address.
internal sealed record MailAnswer(bool MailDelayed = false, string? Note = null)
{
    // Field name of the fixed sentence from #253, kept only here.
    public const string NoteField = "notice";

    // A body the client cannot read only loses the note, the mail is on its way either way.
    public static async Task<MailAnswer> ReadAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            var body = await response.Content.ReadFromJsonAsync(MailAnswerJson.Default.MailAnswerBody, cancellationToken);
            return new MailAnswer(body?.MailDelayed == true, ProblemTitle.Sentence(body?.Note));
        }
        catch (Exception exception) when (exception is JsonException or NotSupportedException)
        {
            return new MailAnswer();
        }
    }

    // The detail of a 429 problem, null if there is none fit to show.
    public static async Task<string?> DetailAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (!string.Equals(response.Content.Headers.ContentType?.MediaType, "application/problem+json", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        try
        {
            var problem = await response.Content.ReadFromJsonAsync(MailAnswerJson.Default.ProblemDetail, cancellationToken);
            return ProblemTitle.Sentence(problem?.Detail);
        }
        catch (Exception exception) when (exception is JsonException or NotSupportedException)
        {
            return null;
        }
    }

    // Code, title and trace of a refusal, null for a non-problem body.
    public static async Task<ProblemDetail?> RefusalAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (!string.Equals(response.Content.Headers.ContentType?.MediaType, "application/problem+json", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        try
        {
            return await response.Content.ReadFromJsonAsync(MailAnswerJson.Default.ProblemDetail, cancellationToken);
        }
        catch (Exception exception) when (exception is JsonException or NotSupportedException)
        {
            return null;
        }
    }
}

internal sealed record ConfirmRequest(string Token);

internal sealed record ResetRequest(string Token, string Password);

internal sealed record MailRequest(string Email);

internal sealed record MailAnswerBody(bool MailDelayed, [property: JsonPropertyName(MailAnswer.NoteField)] string? Note);

internal sealed record ProblemDetail(string? Detail = null, string? Code = null, string? Title = null, string? TraceId = null);

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(MailRequest))]
[JsonSerializable(typeof(ConfirmRequest))]
[JsonSerializable(typeof(ResetRequest))]
[JsonSerializable(typeof(MailAnswerBody))]
[JsonSerializable(typeof(ProblemDetail))]
internal sealed partial class MailAnswerJson : JsonSerializerContext;