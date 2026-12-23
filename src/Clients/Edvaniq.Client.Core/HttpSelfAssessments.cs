using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Edvaniq.Client.Core;

// Goes through the web host and needs a login.
public sealed class HttpSelfAssessments(HttpClient http) : ISelfAssessments
{
    public const string Path = "api/learningengine/self-assessments";

    public Task<CallOutcome<IReadOnlyList<TopicRating>>> ListAsync(Guid learningGoalId, CancellationToken cancellationToken = default) =>
        CallAsync<RatingListBody, IReadOnlyList<TopicRating>>(
            () => http.GetAsync($"{Path}?learningGoalId={learningGoalId:D}", cancellationToken),
            RatingJson.Default.RatingListBody,
            body => [.. body.Topics.Select(topic => topic.ToRating())],
            cancellationToken);

    public Task<CallOutcome<SavedRatings>> SaveAsync(IReadOnlyDictionary<Guid, int> ratings, CancellationToken cancellationToken = default) =>
        CallAsync(
            () => http.PutAsJsonAsync(
                Path,
                new RatingsToSave([.. ratings.Select(rating => new RatingToSave(rating.Key, rating.Value))]),
                RatingJson.Default.RatingsToSave,
                cancellationToken),
            RatingJson.Default.SavedRatingsBody,
            body => new SavedRatings([.. body.Topics.Select(topic => topic.ToRating())], body.UnknownTopicIds),
            cancellationToken);

    private static Task<CallOutcome<T>> CallAsync<TBody, T>(
        Func<Task<HttpResponseMessage>> send, JsonTypeInfo<TBody> type, Func<TBody, T> value, CancellationToken cancellationToken)
        where TBody : class =>
        HostCall.GuardAsync(
            async () =>
            {
                using var response = await send();
                if (response.StatusCode == HttpStatusCode.Unauthorized)
                {
                    return CallOutcome<T>.SignedOut;
                }

                if (response.StatusCode == HttpStatusCode.TooManyRequests)
                {
                    return await LimitAnswer.ReadAsync<T>(response, cancellationToken);
                }

                if (!response.IsSuccessStatusCode)
                {
                    return CallOutcome<T>.Failed(await ProblemTrace.ReadAsync(response, cancellationToken));
                }

                return await response.Content.ReadFromJsonAsync(type, cancellationToken) is { } body
                    ? CallOutcome<T>.Ok(value(body))
                    : CallOutcome<T>.Failed();
            },
            cancellationToken);
}

internal sealed record RatingsToSave(IReadOnlyList<RatingToSave> Ratings);

internal sealed record RatingToSave(Guid TopicId, int Rating);

internal sealed record RatingListBody(IReadOnlyList<RatingBody> Topics);

internal sealed record SavedRatingsBody(IReadOnlyList<RatingBody> Topics, IReadOnlyList<Guid> UnknownTopicIds);

internal sealed record RatingBody(Guid TopicId, bool Locked, int? Rating = null)
{
    // a number off the scale has no radio button
    public TopicRating ToRating() =>
        new(TopicId, Rating is >= SelfAssessmentValues.Lowest and <= SelfAssessmentValues.Highest ? Rating : null, Locked);
}

// Source-generated for the trimmed browser app.
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, RespectRequiredConstructorParameters = true, RespectNullableAnnotations = true)]
[JsonSerializable(typeof(RatingsToSave))]
[JsonSerializable(typeof(RatingListBody))]
[JsonSerializable(typeof(SavedRatingsBody))]
internal sealed partial class RatingJson : JsonSerializerContext;