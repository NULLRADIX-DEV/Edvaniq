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

    public async Task<CallOutcome<IReadOnlyList<OwnCardsOfTopic>>> CountOwnAsync(CancellationToken cancellationToken = default) =>
        Map(await GetAsync($"{Path}/own-counts", CardJson.Default.OwnCardCounts, cancellationToken), counts => counts.Topics);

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

    public Task<CallOutcome<TodaysCards>> ListTodayAsync(Guid? topicId = null, int? limit = null, CancellationToken cancellationToken = default) =>
        ListAsync(topicId is { } topic ? [topic] : [], limit, [], cancellationToken);

    public Task<CallOutcome<TodaysCards>> ListForReviewAsync(ReviewCards cards, CancellationToken cancellationToken = default) =>
        ListAsync(cards.TopicIds, cards.Limit, cards.SessionIds, cancellationToken);

    private async Task<CallOutcome<TodaysCards>> ListAsync(
        IReadOnlyList<Guid> topicIds, int? limit, IReadOnlyList<Guid> sessionIds, CancellationToken cancellationToken)
    {
        var outcome = await GetAsync(TodayPath(topicIds, limit, sessionIds), CardJson.Default.SentToday, cancellationToken);
        return outcome is { Result: CallResult.Ok, Value.Cards: null }
            ? CallOutcome<TodaysCards>.Failed()
            : Map(outcome, today => new TodaysCards([.. today.Cards.Select(ToCard)], today.RemainingDue, today.NewCardLimitReached));
    }

    public Task<CallOutcome<ReviewedCard>> ReviewAsync(CardReview review, CancellationToken cancellationToken = default) =>
        HostCall.GuardAsync(
            async () =>
            {
                var body = new ReviewToSend(review.Number, NameOf(review.Rating), review.ResponseTimeMs, review.SessionId);
                using var response = await http.PostAsJsonAsync($"{Path}/{review.CardId:D}/reviews", body, CardJson.Default.ReviewToSend, cancellationToken);
                return response.StatusCode switch
                {
                    HttpStatusCode.OK => await response.Content.ReadFromJsonAsync(CardJson.Default.StoredReview, cancellationToken) is { } stored
                        && RatingOf(stored.Rating) is { } rating
                            ? CallOutcome<ReviewedCard>.Ok(new ReviewedCard(rating, stored.NextReviewNumber))
                            : CallOutcome<ReviewedCard>.Failed(),
                    HttpStatusCode.Unauthorized => CallOutcome<ReviewedCard>.SignedOut,
                    HttpStatusCode.NotFound => new CallOutcome<ReviewedCard>(CallResult.NotFound),
                    HttpStatusCode.Conflict => new CallOutcome<ReviewedCard>(CallResult.Rejected),
                    HttpStatusCode.TooManyRequests => await LimitAnswer.ReadAsync<ReviewedCard>(response, cancellationToken),
                    _ => CallOutcome<ReviewedCard>.Failed(await ProblemTrace.ReadAsync(response, cancellationToken)),
                };
            },
            cancellationToken);

    private static string TodayPath(IReadOnlyList<Guid> topicIds, int? limit, IReadOnlyList<Guid> sessionIds)
    {
        string[] query =
        [
            .. topicIds.Select(topic => $"topicId={topic:D}"),
            .. limit is { } most ? [$"limit={most}"] : Array.Empty<string>(),
            .. sessionIds.Select(session => $"sessionId={session:D}"),
        ];
        return query.Length == 0 ? $"{Path}/today" : $"{Path}/today?{string.Join('&', query)}";
    }

    private static string NameOf(CardRating rating) => rating switch
    {
        CardRating.Again => "again",
        CardRating.Hard => "hard",
        CardRating.Good => "good",
        _ => "easy",
    };

    private static CardRating? RatingOf(string? name) => name switch
    {
        "again" => CardRating.Again,
        "hard" => CardRating.Hard,
        "good" => CardRating.Good,
        "easy" => CardRating.Easy,
        _ => null,
    };

    public async Task<CallOutcome<CardsWithoutTopic>> WithoutTopicAsync(CancellationToken cancellationToken = default) =>
        Map(
            await GetAsync($"{Path}/without-topic", CardJson.Default.SentCardsWithoutTopic, cancellationToken),
            sent => new CardsWithoutTopic(sent.Count, [.. sent.Cards.Select(ToCard)]));

    public Task<CallOutcome<MovedCards>> AssignAllAsync(Guid topicId, CancellationToken cancellationToken = default) =>
        MoveAsync(
            () => http.PutAsJsonAsync($"{Path}/without-topic/topic", new TopicToAssign(topicId), CardJson.Default.TopicToAssign, cancellationToken),
            async response => (await response.Content.ReadFromJsonAsync(CardJson.Default.AssignedCards, cancellationToken))?.Assigned,
            cancellationToken);

    // Any other text would start its history anew
    public Task<CallOutcome<MovedCards>> MoveAsync(CardInfo card, Guid topicId, CancellationToken cancellationToken = default) =>
        MoveAsync(
            () => http.PutAsJsonAsync(
                $"{Path}/{card.Id:D}", new CardToMove(card.Front.Raw, card.Back.Raw, topicId), CardJson.Default.CardToMove, cancellationToken),
            async response => await response.Content.ReadFromJsonAsync(CardJson.Default.SentCard, cancellationToken) is null ? null : 1,
            cancellationToken);

    public Task<CallOutcome<CreatedCards>> CreateAsync(NewCard card, CancellationToken cancellationToken = default) =>
        HostCall.GuardAsync(
            async () =>
            {
                using var response = await http.PostAsJsonAsync(Path, card, CardJson.Default.NewCard, cancellationToken);
                switch (response.StatusCode)
                {
                    case HttpStatusCode.Created:
                        return await response.Content.ReadFromJsonAsync(CardJson.Default.SentNewCards, cancellationToken) is { Cards.Count: > 0 and var count }
                            ? CallOutcome<CreatedCards>.Ok(new CreatedCards(count))
                            : CallOutcome<CreatedCards>.Failed();
                    case HttpStatusCode.Unauthorized:
                        return CallOutcome<CreatedCards>.SignedOut;
                    case HttpStatusCode.TooManyRequests:
                        return await LimitAnswer.ReadAsync<CreatedCards>(response, cancellationToken);
                    case HttpStatusCode.NotFound:
                        return new CallOutcome<CreatedCards>(CallResult.Rejected, new CreatedCards(Refusal: TopicRefusal.TopicGone));
                    case HttpStatusCode.Conflict:
                        return new CallOutcome<CreatedCards>(CallResult.Rejected, new CreatedCards(Refusal: TopicRefusal.TopicHidden));
                    case HttpStatusCode.BadRequest:
                        var (fields, traceId) = await FieldErrors.ReadAsync(response, CardFields.All, cancellationToken);
                        return fields.Count > 0
                            ? new CallOutcome<CreatedCards>(CallResult.Rejected, FieldErrors: fields, Messages: [.. fields.Values])
                            : new CallOutcome<CreatedCards>(CallResult.Failed, new CreatedCards(Refusal: TopicRefusal.Unavailable), traceId);
                    case HttpStatusCode.ServiceUnavailable:
                        return new CallOutcome<CreatedCards>(
                            CallResult.Failed, new CreatedCards(Refusal: TopicRefusal.Unavailable), await ProblemTrace.ReadAsync(response, cancellationToken));
                    default:
                        return CallOutcome<CreatedCards>.Failed(await ProblemTrace.ReadAsync(response, cancellationToken));
                }
            },
            cancellationToken);

    public Task<CallOutcome<CardInfo>> EditAsync(Guid cardId, EditedCard card, CancellationToken cancellationToken = default) =>
        ChangeAsync(() => http.PutAsJsonAsync($"{Path}/{cardId:D}", card, CardJson.Default.EditedCard, cancellationToken), cancellationToken);

    public Task<CallOutcome<CardInfo>> SuspendAsync(Guid cardId, bool suspended, CancellationToken cancellationToken = default) =>
        ChangeAsync(
            () => suspended
                ? http.PutAsync($"{Path}/{cardId:D}/suspended", content: null, cancellationToken)
                : http.DeleteAsync($"{Path}/{cardId:D}/suspended", cancellationToken),
            cancellationToken);

    public Task<CallOutcome<bool>> DeleteAsync(Guid cardId, CancellationToken cancellationToken = default) =>
        HostCall.GuardAsync(
            async () =>
            {
                using var response = await http.DeleteAsync($"{Path}/{cardId:D}", cancellationToken);
                return response.StatusCode switch
                {
                    HttpStatusCode.NoContent => CallOutcome<bool>.Ok(true),
                    HttpStatusCode.Unauthorized => CallOutcome<bool>.SignedOut,
                    HttpStatusCode.TooManyRequests => await LimitAnswer.ReadAsync<bool>(response, cancellationToken),
                    HttpStatusCode.NotFound => new CallOutcome<bool>(CallResult.NotFound),
                    _ => CallOutcome<bool>.Failed(await ProblemTrace.ReadAsync(response, cancellationToken)),
                };
            },
            cancellationToken);

    private static Task<CallOutcome<CardInfo>> ChangeAsync(Func<Task<HttpResponseMessage>> call, CancellationToken cancellationToken) =>
        HostCall.GuardAsync(
            async () =>
            {
                using var response = await call();
                switch (response.StatusCode)
                {
                    case HttpStatusCode.OK:
                        return await response.Content.ReadFromJsonAsync(CardJson.Default.SentCard, cancellationToken) is { } card
                            ? CallOutcome<CardInfo>.Ok(ToCard(card))
                            : CallOutcome<CardInfo>.Failed();
                    case HttpStatusCode.Unauthorized:
                        return CallOutcome<CardInfo>.SignedOut;
                    case HttpStatusCode.TooManyRequests:
                        return await LimitAnswer.ReadAsync<CardInfo>(response, cancellationToken);
                    case HttpStatusCode.NotFound:
                        return new CallOutcome<CardInfo>(CallResult.NotFound);
                    case HttpStatusCode.BadRequest:
                        var (fields, traceId) = await FieldErrors.ReadAsync(response, CardFields.All, cancellationToken);
                        return fields.Count > 0
                            ? new CallOutcome<CardInfo>(CallResult.Rejected, FieldErrors: fields, Messages: [.. fields.Values])
                            : CallOutcome<CardInfo>.Failed(traceId);
                    default:
                        return CallOutcome<CardInfo>.Failed(await ProblemTrace.ReadAsync(response, cancellationToken));
                }
            },
            cancellationToken);

    private static Task<CallOutcome<MovedCards>> MoveAsync(
        Func<Task<HttpResponseMessage>> call, Func<HttpResponseMessage, Task<int?>> read, CancellationToken cancellationToken) =>
        HostCall.GuardAsync(
            async () =>
            {
                using var response = await call();
                switch (response.StatusCode)
                {
                    case HttpStatusCode.OK:
                        return await read(response) is { } moved
                            ? CallOutcome<MovedCards>.Ok(new MovedCards(moved))
                            : CallOutcome<MovedCards>.Failed();
                    case HttpStatusCode.Unauthorized:
                        return CallOutcome<MovedCards>.SignedOut;
                    case HttpStatusCode.TooManyRequests:
                        return await LimitAnswer.ReadAsync<MovedCards>(response, cancellationToken);
                    case HttpStatusCode.NotFound:
                        return (await ProblemAsync(response, cancellationToken)).Code == "topicNotFound"
                            ? Refused(TopicRefusal.TopicGone)
                            : new CallOutcome<MovedCards>(CallResult.NotFound);
                    case HttpStatusCode.Conflict:
                        var problem = await ProblemAsync(response, cancellationToken);
                        return problem.Code == "topicHidden"
                            ? Refused(TopicRefusal.TopicHidden)
                            : CallOutcome<MovedCards>.Failed(ProblemTrace.Check(problem.TraceId));
                    case HttpStatusCode.ServiceUnavailable:
                        return new CallOutcome<MovedCards>(
                            CallResult.Failed, new MovedCards(Refusal: TopicRefusal.Unavailable), await ProblemTrace.ReadAsync(response, cancellationToken));
                    default:
                        return CallOutcome<MovedCards>.Failed(await ProblemTrace.ReadAsync(response, cancellationToken));
                }
            },
            cancellationToken);

    private static CallOutcome<MovedCards> Refused(TopicRefusal refusal) => new(CallResult.Rejected, new MovedCards(Refusal: refusal));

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

    private static async Task<CardRefusal> RefusalAsync(HttpResponseMessage response, CancellationToken cancellationToken) =>
        (await ProblemAsync(response, cancellationToken)).Code switch
        {
            "notWrong" => CardRefusal.NotWrong,
            "flagged" => CardRefusal.Flagged,
            "tooLong" => CardRefusal.TooLong,
            "removed" => CardRefusal.Removed,
            _ => CardRefusal.Other,
        };

    // Only the code tells the refusals apart, never the text
    private static async Task<CardProblem> ProblemAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (!string.Equals(response.Content.Headers.ContentType?.MediaType, "application/problem+json", StringComparison.OrdinalIgnoreCase))
        {
            return new CardProblem();
        }

        try
        {
            return await response.Content.ReadFromJsonAsync(CardJson.Default.CardProblem, cancellationToken) ?? new CardProblem();
        }
        catch (JsonException)
        {
            return new CardProblem();
        }
    }
}

internal sealed record AnswerToSave(Guid AnswerId);

internal sealed record SavedAnswer(bool AlreadySaved);

internal sealed record CardProblem(string? Code = null, string? TraceId = null);

internal sealed record CardCounts(IReadOnlyList<TopicCardCount> Topics);

internal sealed record OwnCardCounts(IReadOnlyList<OwnCardsOfTopic> Topics);

internal sealed record SentCardPage(IReadOnlyList<SentCard> Cards, string? NextCursor = null);

internal sealed record SentToday(IReadOnlyList<SentCard> Cards, int RemainingDue, bool NewCardLimitReached = false);

internal sealed record ReviewToSend(int Number, string Rating, int ResponseTimeMs, Guid? SessionId);

internal sealed record StoredReview(string Rating, int NextReviewNumber);

internal sealed record SentCardsWithoutTopic(int Count, IReadOnlyList<SentCard> Cards);

internal sealed record SentNewCards(IReadOnlyList<SentCard> Cards);

internal sealed record TopicToAssign(Guid TopicId);

internal sealed record AssignedCards(int Assigned);

internal sealed record CardToMove(string Front, string Back, Guid TopicId);

internal sealed record SentCard(
    Guid Id, Guid TopicId, string Front, string Back, string Origin, bool Suspended, bool TextChanged, int NextReviewNumber,
    Guid? PairId = null, DateOnly? DueOn = null, string? Explanation = null, CardSource? Source = null);

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, RespectRequiredConstructorParameters = true)]
[JsonSerializable(typeof(AnswerToSave))]
[JsonSerializable(typeof(SavedAnswer))]
[JsonSerializable(typeof(CardProblem))]
[JsonSerializable(typeof(CardCounts))]
[JsonSerializable(typeof(OwnCardCounts))]
[JsonSerializable(typeof(SentCardPage))]
[JsonSerializable(typeof(SentToday))]
[JsonSerializable(typeof(ReviewToSend))]
[JsonSerializable(typeof(StoredReview))]
[JsonSerializable(typeof(SentCardsWithoutTopic))]
[JsonSerializable(typeof(TopicToAssign))]
[JsonSerializable(typeof(AssignedCards))]
[JsonSerializable(typeof(CardToMove))]
[JsonSerializable(typeof(EditedCard))]
[JsonSerializable(typeof(NewCard))]
[JsonSerializable(typeof(SentNewCards))]
[JsonSerializable(typeof(SentCard))]
internal sealed partial class CardJson : JsonSerializerContext;