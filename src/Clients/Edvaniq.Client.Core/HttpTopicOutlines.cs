using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Edvaniq.Client.Core;

// A 429 or 503 brings its sentence in the title, as for summaries.
public sealed partial class HttpTopicOutlines(HttpClient http) : ITopicOutlines
{
    public const string Path = "api/content/outlines";

    public Task<CallOutcome<TopicOutline>> LatestAsync(Guid learningGoalId, CancellationToken cancellationToken = default) =>
        CallAsync(
            token => http.GetAsync($"{Path}?learningGoalId={learningGoalId:D}", token), outline => outline, RefusedInputAsync, cancellationToken);

    public Task<CallOutcome<TopicOutline>> RequestAsync(OutlineRequest request, CancellationToken cancellationToken = default) =>
        CallAsync(
            token => http.PostAsJsonAsync(Path, request, OutlineJson.Default.OutlineRequest, token),
            outline => outline,
            RefusedInputAsync,
            cancellationToken);

    public Task<CallOutcome<OutlineConfirmation>> ConfirmAsync(
        Guid id, IReadOnlyList<OutlineTopic> topics, CancellationToken cancellationToken = default) =>
        CallAsync(
            token => http.PutAsJsonAsync(
                $"{Path}/{id:D}/confirmation",
                new ConfirmedOutline([.. topics.Select(topic => new ConfirmedTopic(topic.Name, topic.Subtopics))]),
                OutlineJson.Default.ConfirmedOutline,
                token),
            outline => new OutlineConfirmation(outline),
            RefusedConfirmationAsync,
            cancellationToken);

    private static Task<CallOutcome<T>> CallAsync<T>(
        Func<CancellationToken, Task<HttpResponseMessage>> send,
        Func<TopicOutline, T> value,
        Func<HttpResponseMessage, CancellationToken, Task<CallOutcome<T>>> refused,
        CancellationToken cancellationToken) =>
        HostCall.GuardAsync(
            async () =>
            {
                using var response = await send(cancellationToken);
                switch (response.StatusCode)
                {
                    case HttpStatusCode.Unauthorized:
                        return CallOutcome<T>.SignedOut;
                    case HttpStatusCode.NotFound:
                        return new CallOutcome<T>(CallResult.NotFound);
                    case HttpStatusCode.TooManyRequests:
                        return await LimitAnswer.ReadAsync<T>(response, cancellationToken);
                    case HttpStatusCode.ServiceUnavailable:
                        // without a sentence it's the gateway, a connection problem
                        return await ProblemTitle.ReadAsync(response, cancellationToken) is { } paused
                            ? new CallOutcome<T>(CallResult.Limited, Messages: [paused])
                            : CallOutcome<T>.Failed();
                    case HttpStatusCode.BadRequest or HttpStatusCode.Conflict:
                        return await refused(response, cancellationToken);
                    case var _ when !response.IsSuccessStatusCode:
                        return CallOutcome<T>.Failed(await ProblemTrace.ReadAsync(response, cancellationToken));
                }

                return (await response.Content.ReadFromJsonAsync(OutlineJson.Default.OutlineBody, cancellationToken))?.ToOutline() is { } outline
                    ? CallOutcome<T>.Ok(value(outline))
                    : CallOutcome<T>.Failed();
            },
            cancellationToken);

    private static async Task<CallOutcome<TopicOutline>> RefusedInputAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var (fields, traceId) = await FieldErrors.ReadAsync(response, OutlineValues.Fields.All, cancellationToken);
        return fields.Count > 0
            ? new CallOutcome<TopicOutline>(CallResult.Rejected, FieldErrors: fields, Messages: [.. fields.Values])
            : CallOutcome<TopicOutline>.Failed(traceId);
    }

    // Only code and keys count. A refusal that names neither is no fault of the user.
    private static async Task<CallOutcome<OutlineConfirmation>> RefusedConfirmationAsync(
        HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (!string.Equals(response.Content.Headers.ContentType?.MediaType, "application/problem+json", StringComparison.OrdinalIgnoreCase))
        {
            return CallOutcome<OutlineConfirmation>.Failed();
        }

        ConfirmationProblem? problem;
        try
        {
            problem = await response.Content.ReadFromJsonAsync(OutlineJson.Default.ConfirmationProblem, cancellationToken);
        }
        catch (JsonException)
        {
            return CallOutcome<OutlineConfirmation>.Failed();
        }

        var refusal = problem?.Code switch
        {
            "tooManyTopics" => OutlineRefusal.TooManyTopics,
            "tooManySubtopics" => OutlineRefusal.TooManySubtopics,
            "notReady" => OutlineRefusal.NotReady,
            "alreadyConfirmed" => OutlineRefusal.AlreadyConfirmed,
            "goalHasLessons" => OutlineRefusal.GoalHasLessons,
            _ => OutlineRefusal.Other,
        };
        List<OutlineNameError> names = [.. (problem?.Errors ?? []).Select(error => NameError(error.Key, error.Value)).OfType<OutlineNameError>()];
        return refusal == OutlineRefusal.Other && names.Count == 0
            ? CallOutcome<OutlineConfirmation>.Failed(ProblemTrace.Check(problem?.TraceId))
            : new CallOutcome<OutlineConfirmation>(
                response.StatusCode == HttpStatusCode.Conflict ? CallResult.Conflict : CallResult.Rejected,
                new OutlineConfirmation(Refusal: refusal, NameErrors: names));
    }

    private static OutlineNameError? NameError(string key, string[]? texts)
    {
        var match = NameKey().Match(key);
        return match.Success
            && int.TryParse(match.Groups["topic"].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out var topic)
            && texts?.FirstOrDefault(text => !string.IsNullOrWhiteSpace(text)) is { } text
            ? new OutlineNameError(
                topic,
                int.TryParse(match.Groups["subtopic"].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out var subtopic) ? subtopic : null,
                text)
            : null;
    }

    // topics[3].name or topics[3].subtopics[1]
    [GeneratedRegex(@"^topics\[(?<topic>\d+)\]\.(name|subtopics\[(?<subtopic>\d+)\])$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NameKey();
}

internal sealed record ConfirmedOutline(IReadOnlyList<ConfirmedTopic> Topics);

internal sealed record ConfirmedTopic(string Name, IReadOnlyList<string> Subtopics);

internal sealed record ConfirmationProblem(Dictionary<string, string[]?>? Errors = null, string? Code = null, string? TraceId = null);

internal sealed record OutlineBody(
    Guid Id,
    Guid LearningGoalId,
    string Subject,
    int Weeks,
    string Status,
    string? Goal = null,
    IReadOnlyList<OutlineTopicBody>? Topics = null,
    string? FailureCode = null,
    string? FailureReason = null,
    DateTimeOffset? ConfirmedAt = null,
    bool Direct = false,
    IReadOnlyList<string>? Areas = null)
{
    // Null for a status this version doesn't know, and for one with nothing to show.
    public TopicOutline? ToOutline()
    {
        OutlineStatus? status = Status switch
        {
            "pending" => OutlineStatus.Pending,
            "ready" => OutlineStatus.Ready,
            "failed" => OutlineStatus.Failed,
            "unclear" => OutlineStatus.Unclear,
            _ => null,
        };
        return status is null || (status == OutlineStatus.Ready && Topics is not { Count: > 0 })
            || (status == OutlineStatus.Unclear && Areas is not { Count: > 0 })
            ? null
            : new TopicOutline(
                Id,
                LearningGoalId,
                Subject,
                Goal,
                Weeks,
                status.Value,
                [.. (Topics ?? []).Select(topic => new OutlineTopic(topic.Name, topic.Subtopics ?? [], topic.Lesson?.ToLesson()))],
                string.IsNullOrWhiteSpace(FailureReason) ? null : FailureReason.Trim(),
                FailureCode == "Inappropriate",
                ConfirmedAt is not null,
                Direct,
                Areas ?? []);
    }
}

internal sealed record OutlineTopicBody(string Name, IReadOnlyList<string>? Subtopics = null, LessonBody? Lesson = null);

internal sealed record LessonBody(string Status, Guid? DocumentId = null, string? WaitsFor = null, string? FailureReason = null)
{
    // One this version doesn't know counts as waiting, the next look may know more.
    public OutlineLesson ToLesson() => new(
        (Status, WaitsFor) switch
        {
            ("writing", _) => LessonStatus.Writing,
            ("questions", _) => LessonStatus.Questions,
            ("ready", _) => LessonStatus.Ready,
            ("failed", _) => LessonStatus.Failed,
            (_, "quota") => LessonStatus.WaitingForQuota,
            (_, "ai") => LessonStatus.WaitingForAi,
            _ => LessonStatus.Waiting,
        },
        DocumentId,
        string.IsNullOrWhiteSpace(FailureReason) ? null : FailureReason.Trim());
}

// Source-generated for the trimmed browser app.
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, RespectRequiredConstructorParameters = true, RespectNullableAnnotations = true)]
[JsonSerializable(typeof(OutlineRequest))]
[JsonSerializable(typeof(OutlineBody))]
[JsonSerializable(typeof(ConfirmedOutline))]
[JsonSerializable(typeof(ConfirmationProblem))]
internal sealed partial class OutlineJson : JsonSerializerContext;