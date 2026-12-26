using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Edvaniq.Client.Core;

// Content puts the sentence for the user into the title of its problems
public sealed class HttpCardRequests(HttpClient http) : ICardRequests
{
    public Task<CallOutcome<CardBatch>> RequestAsync(Guid topicId, CancellationToken cancellationToken = default) =>
        CallAsync(token => http.PostAsync(PathOf(topicId), content: null, token), cancellationToken);

    public Task<CallOutcome<CardBatch>> GetAsync(Guid topicId, CancellationToken cancellationToken = default) =>
        CallAsync(token => http.GetAsync(PathOf(topicId), token), cancellationToken);

    public static string PathOf(Guid topicId) => $"{HttpTopicSummaries.TopicsPath}/{topicId:D}/cards";

    private static Task<CallOutcome<CardBatch>> CallAsync(
        Func<CancellationToken, Task<HttpResponseMessage>> send, CancellationToken cancellationToken) =>
        HostCall.GuardAsync(
            async () =>
            {
                using var response = await send(cancellationToken);
                switch (response.StatusCode)
                {
                    case HttpStatusCode.Unauthorized:
                        return CallOutcome<CardBatch>.SignedOut;
                    case HttpStatusCode.NotFound:
                        return new CallOutcome<CardBatch>(CallResult.NotFound);
                    case HttpStatusCode.Conflict:
                        return await ProblemTitle.ReadAsync(response, cancellationToken) is { } noMaterial
                            ? new CallOutcome<CardBatch>(CallResult.NotReady, Messages: [noMaterial])
                            : CallOutcome<CardBatch>.Failed();
                    case HttpStatusCode.TooManyRequests:
                        return await LimitAnswer.ReadAsync<CardBatch>(response, cancellationToken);
                    case HttpStatusCode.ServiceUnavailable:
                        // Without a sentence it came from the gateway
                        return await ProblemTitle.ReadAsync(response, cancellationToken) is { } paused
                            ? new CallOutcome<CardBatch>(CallResult.Limited, Messages: [paused])
                            : CallOutcome<CardBatch>.Failed();
                    case var _ when !response.IsSuccessStatusCode:
                        return CallOutcome<CardBatch>.Failed(await ProblemTrace.ReadAsync(response, cancellationToken));
                }

                return await response.Content.ReadFromJsonAsync(CardBatchJson.Default.CardBatchBody, cancellationToken) is { } body
                    && body.ToBatch() is { } batch
                    ? CallOutcome<CardBatch>.Ok(batch)
                    : CallOutcome<CardBatch>.Failed();
            },
            cancellationToken);
}

internal sealed record CardBatchBody(string Status, DateTime RequestedAt, int? NewCards = null, string? FailureReason = null)
{
    // Null for a status this version doesn't know
    public CardBatch? ToBatch()
    {
        CardBatchStatus? status = Status switch
        {
            "pending" => CardBatchStatus.Pending,
            "ready" => CardBatchStatus.Ready,
            "failed" => CardBatchStatus.Failed,
            _ => null,
        };
        return status is { } known
            ? new CardBatch(known, NewCards ?? 0, string.IsNullOrWhiteSpace(FailureReason) ? null : FailureReason.Trim(), RequestedAt)
            : null;
    }
}

// Source-generated for the trimmed browser app
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, RespectRequiredConstructorParameters = true)]
[JsonSerializable(typeof(CardBatchBody))]
internal sealed partial class CardBatchJson : JsonSerializerContext;