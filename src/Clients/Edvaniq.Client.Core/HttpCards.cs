using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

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

    public async Task<CallOutcome<IReadOnlyList<TopicCardCount>>> CountAsync(CancellationToken cancellationToken = default) =>
        Map(await GetAsync($"{Path}/counts", CardJson.Default.CardCounts, cancellationToken), counts => counts.Topics);

    public async Task<CallOutcome<CardPage>> PageAsync(
        Guid topicId, string? origin = null, string? cursor = null, CancellationToken cancellationToken = default)
    {
        var path = $"{Path}?topicId={topicId:D}"
            + (origin is null ? "" : $"&origin={Uri.EscapeDataString(origin)}")
            + (cursor is null ? "" : $"&cursor={Uri.EscapeDataString(cursor)}");
        return Map(
            await GetAsync(path, CardJson.Default.SentCardPage, cancellationToken),
            page => new CardPage([.. page.Cards.Select(ToCard)], page.NextCursor));
    }

    public Task<CallOutcome<bool>> FlagAsync(Guid cardId, ReportReason? reason, CancellationToken cancellationToken = default) =>
        ContentFlag.SendAsync(http, $"{Path}/{cardId:D}/flag", reason, cancellationToken);

    private Task<CallOutcome<T>> GetAsync<T>(string path, JsonTypeInfo<T> answer, CancellationToken cancellationToken) =>
        HostCall.GuardAsync(
            async () =>
            {
                using var response = await http.GetAsync(path, cancellationToken);
                switch (response.StatusCode)
                {
                    case HttpStatusCode.Unauthorized:
                        return CallOutcome<T>.SignedOut;
                    case HttpStatusCode.TooManyRequests:
                        return await LimitAnswer.ReadAsync<T>(response, cancellationToken);
                    case var _ when !response.IsSuccessStatusCode:
                        return CallOutcome<T>.Failed(await ProblemTrace.ReadAsync(response, cancellationToken));
                }

                return await response.Content.ReadFromJsonAsync(answer, cancellationToken) is { } value
                    ? CallOutcome<T>.Ok(value)
                    : CallOutcome<T>.Failed();
            },
            cancellationToken);

    private static CallOutcome<TTo> Map<TFrom, TTo>(CallOutcome<TFrom> outcome, Func<TFrom, TTo> map) =>
        outcome is { Result: CallResult.Ok, Value: { } value }
            ? CallOutcome<TTo>.Ok(map(value))
            : new CallOutcome<TTo>(outcome.Result, default, outcome.TraceId, outcome.Messages, outcome.FieldErrors, outcome.RetryAfter);

    private static CardInfo ToCard(SentCard card)
    {
        Func<string, CardText> text = card.Origin == CardOrigins.Own ? CardText.Own : CardText.Markdown;
        return new CardInfo(
            card.Id,
            card.TopicId,
            text(card.Front),
            card.Origin == CardOrigins.Mistake ? CardText.Answers(card.Back) : text(card.Back),
            card.Origin,
            card.Suspended,
            card.TextChanged,
            card.PairId,
            card.DueOn,
            card.NextReviewNumber,
            string.IsNullOrWhiteSpace(card.Explanation) ? null : text(card.Explanation),
            card.Source);
    }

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

internal sealed record CardCounts(IReadOnlyList<TopicCardCount> Topics);

internal sealed record SentCardPage(IReadOnlyList<SentCard> Cards, string? NextCursor = null);

internal sealed record SentCard(
    Guid Id, Guid TopicId, string Front, string Back, string Origin, bool Suspended, bool TextChanged, int NextReviewNumber,
    Guid? PairId = null, DateOnly? DueOn = null, string? Explanation = null, CardSource? Source = null);

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, RespectRequiredConstructorParameters = true)]
[JsonSerializable(typeof(AnswerToSave))]
[JsonSerializable(typeof(SavedAnswer))]
[JsonSerializable(typeof(CardProblem))]
[JsonSerializable(typeof(CardCounts))]
[JsonSerializable(typeof(SentCardPage))]
internal sealed partial class CardJson : JsonSerializerContext;