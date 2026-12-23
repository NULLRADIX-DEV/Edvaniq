using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Edvaniq.Client.Core;

// Goes to Flashcards through the web host, only with a login
public sealed class HttpCards(HttpClient http) : ICards
{
    public const string Path = "api/flashcards/cards";

    public Task<CallOutcome<SavedCard>> SaveAnswerAsync(Guid answerId, CancellationToken cancellationToken = default) =>
        HostCall.GuardAsync(
            async () =>
            {
                using var response = await http.PostAsJsonAsync(
                    $"{Path}/from-answer", new AnswerToSave(answerId), CardJson.Default.AnswerToSave, cancellationToken);
                switch (response.StatusCode)
                {
                    case HttpStatusCode.Created or HttpStatusCode.OK:
                        return await response.Content.ReadFromJsonAsync(CardJson.Default.SavedAnswer, cancellationToken) is { } saved
                            ? CallOutcome<SavedCard>.Ok(new SavedCard(saved.AlreadySaved))
                            : CallOutcome<SavedCard>.Failed();
                    case HttpStatusCode.Unauthorized:
                        return CallOutcome<SavedCard>.SignedOut;
                    case HttpStatusCode.TooManyRequests:
                        return await LimitAnswer.ReadAsync<SavedCard>(response, cancellationToken);
                    case HttpStatusCode.NotFound:
                        return new CallOutcome<SavedCard>(CallResult.NotFound);
                    case HttpStatusCode.Conflict:
                        return new CallOutcome<SavedCard>(
                            CallResult.Rejected, new SavedCard(Refusal: await RefusalAsync(response, cancellationToken)));
                    default:
                        return CallOutcome<SavedCard>.Failed(await ProblemTrace.ReadAsync(response, cancellationToken));
                }
            },
            cancellationToken);

    // Only the code tells the refusals apart, never the text
    private static async Task<CardRefusal> RefusalAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (!string.Equals(response.Content.Headers.ContentType?.MediaType, "application/problem+json", StringComparison.OrdinalIgnoreCase))
        {
            return CardRefusal.Other;
        }

        try
        {
            return (await response.Content.ReadFromJsonAsync(CardJson.Default.CardProblem, cancellationToken))?.Code switch
            {
                "notWrong" => CardRefusal.NotWrong,
                "flagged" => CardRefusal.Flagged,
                "tooLong" => CardRefusal.TooLong,
                "removed" => CardRefusal.Removed,
                _ => CardRefusal.Other,
            };
        }
        catch (JsonException)
        {
            return CardRefusal.Other;
        }
    }
}

internal sealed record AnswerToSave(Guid AnswerId);

internal sealed record SavedAnswer(bool AlreadySaved);

internal sealed record CardProblem(string? Code = null);

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, RespectRequiredConstructorParameters = true)]
[JsonSerializable(typeof(AnswerToSave))]
[JsonSerializable(typeof(SavedAnswer))]
[JsonSerializable(typeof(CardProblem))]
internal sealed partial class CardJson : JsonSerializerContext;