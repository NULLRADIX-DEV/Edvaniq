using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Edvaniq.Client.Core;

// Only a 204 means deleted and only a clear refusal means it isn't, anything else stays unknown.
public sealed class HttpAccountDeletion(HttpClient http) : IAccountDeletion
{
    public const string Path = "api/identity/accounts/deletion";

    public async Task<AccountDeletionOutcome> DeleteAsync(string currentPassword)
    {
        try
        {
            using var response = await http.PostAsJsonAsync(
                Path, new AccountDeletionBody(currentPassword), AccountDeletionJson.Default.AccountDeletionBody);
            return response.StatusCode switch
            {
                HttpStatusCode.NoContent => new AccountDeletionOutcome(AccountDeletionResult.Deleted),
                HttpStatusCode.Unauthorized => new AccountDeletionOutcome(AccountDeletionResult.SignedOut),
                HttpStatusCode.RequestTimeout => await UnknownAsync(response),
                >= HttpStatusCode.BadRequest and < HttpStatusCode.InternalServerError => await RefusalAsync(response),
                _ => await UnknownAsync(response),
            };
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            return new AccountDeletionOutcome(AccountDeletionResult.Unknown);
        }
    }

    // The codes are in docs/tokens.md, "Eigenes Konto löschen".
    private static async Task<AccountDeletionOutcome> RefusalAsync(HttpResponseMessage response)
    {
        var problem = await ReadAsync(response);
        var result = (response.StatusCode, problem?.Code) switch
        {
            (HttpStatusCode.BadRequest, "current_password_invalid") => AccountDeletionResult.PasswordInvalid,
            (HttpStatusCode.Forbidden, "team_account") => AccountDeletionResult.TeamAccount,
            (HttpStatusCode.TooManyRequests, "locked") => AccountDeletionResult.Locked,
            _ => AccountDeletionResult.Refused,
        };
        var message = result == AccountDeletionResult.Refused ? null : ProblemTitle.Sentence(problem?.Title);
        return new AccountDeletionOutcome(result, message, ProblemTrace.Check(problem?.TraceId));
    }

    private static async Task<AccountDeletionOutcome> UnknownAsync(HttpResponseMessage response) =>
        new(AccountDeletionResult.Unknown, TraceId: await ProblemTrace.ReadAsync(response, CancellationToken.None));

    // Null for a body that is no problem, like a proxy's HTML page.
    private static async Task<AccountDeletionProblem?> ReadAsync(HttpResponseMessage response)
    {
        if (!string.Equals(response.Content.Headers.ContentType?.MediaType, "application/problem+json", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        try
        {
            return await response.Content.ReadFromJsonAsync(AccountDeletionJson.Default.AccountDeletionProblem);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

internal sealed record AccountDeletionBody(string CurrentPassword);

internal sealed record AccountDeletionProblem(string? Code = null, string? Title = null, string? TraceId = null);

// Source-generated for the trimmed browser app.
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(AccountDeletionBody))]
[JsonSerializable(typeof(AccountDeletionProblem))]
internal sealed partial class AccountDeletionJson : JsonSerializerContext;