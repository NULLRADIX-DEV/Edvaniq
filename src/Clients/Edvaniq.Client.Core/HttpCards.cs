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
}

internal sealed record CardCounts(IReadOnlyList<TopicCardCount> Topics);

internal sealed record SentCardPage(IReadOnlyList<SentCard> Cards, string? NextCursor = null);

internal sealed record SentCard(
    Guid Id, Guid TopicId, string Front, string Back, string Origin, bool Suspended, bool TextChanged, int NextReviewNumber,
    Guid? PairId = null, DateOnly? DueOn = null, string? Explanation = null, CardSource? Source = null);

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, RespectRequiredConstructorParameters = true)]
[JsonSerializable(typeof(CardCounts))]
[JsonSerializable(typeof(SentCardPage))]
internal sealed partial class CardJson : JsonSerializerContext;