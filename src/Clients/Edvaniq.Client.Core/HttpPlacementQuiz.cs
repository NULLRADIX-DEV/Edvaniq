using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Edvaniq.Client.Core;

// Goes through the web host and needs a login.
public sealed class HttpPlacementQuiz(HttpClient http) : IPlacementQuiz
{
    public const string Path = "api/assessment/quizzes/placement";

    public Task<CallOutcome<PlacementQuiz>> FindAsync(Guid learningGoalId, CancellationToken cancellationToken = default) =>
        QuizAsync(() => http.GetAsync($"{Path}?learningGoalId={learningGoalId:D}", cancellationToken), cancellationToken);

    public Task<CallOutcome<PlacementQuiz>> StartAsync(Guid learningGoalId, CancellationToken cancellationToken = default) =>
        QuizAsync(() => PostAsync(Path, learningGoalId, cancellationToken), cancellationToken);

    public Task<CallOutcome<PlacementQuiz>> FinishAsync(Guid learningGoalId, CancellationToken cancellationToken = default) =>
        QuizAsync(() => PostAsync($"{Path}/finish", learningGoalId, cancellationToken), cancellationToken);

    public Task<CallOutcome<bool>> AnswerAsync(
        PlacementQuestion question, IReadOnlyList<int> chosen, int responseTimeMs, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(question);
        ArgumentNullException.ThrowIfNull(chosen);
        var body = question.IsMultipleChoice
            ? new PlacementAnswerBody(responseTimeMs, Options: [.. chosen.Distinct().Order()])
            : new PlacementAnswerBody(responseTimeMs, Option: chosen.Single());
        return CallAsync(
            () => http.PostAsync(
                $"{Path}/questions/{question.Id:D}/answer",
                JsonContent.Create(body, PlacementJson.Default.PlacementAnswerBody),
                cancellationToken),
            _ => Task.FromResult(CallOutcome<bool>.Ok(true)),
            cancellationToken);
    }

    private Task<HttpResponseMessage> PostAsync(string path, Guid learningGoalId, CancellationToken cancellationToken) =>
        http.PostAsync(path, JsonContent.Create(new PlacementGoalBody(learningGoalId), PlacementJson.Default.PlacementGoalBody), cancellationToken);

    private static Task<CallOutcome<PlacementQuiz>> QuizAsync(Func<Task<HttpResponseMessage>> send, CancellationToken cancellationToken) =>
        CallAsync(
            send,
            async response => (await response.Content.ReadFromJsonAsync(PlacementJson.Default.PlacementBody, cancellationToken))?.ToQuiz() is { } quiz
                ? CallOutcome<PlacementQuiz>.Ok(quiz)
                : CallOutcome<PlacementQuiz>.Failed(),
            cancellationToken);

    private static Task<CallOutcome<T>> CallAsync<T>(
        Func<Task<HttpResponseMessage>> send, Func<HttpResponseMessage, Task<CallOutcome<T>>> read, CancellationToken cancellationToken) =>
        HostCall.GuardAsync(
            async () =>
            {
                using var response = await send();
                return response.StatusCode switch
                {
                    HttpStatusCode.Unauthorized => CallOutcome<T>.SignedOut,
                    HttpStatusCode.TooManyRequests => await LimitAnswer.ReadAsync<T>(response, cancellationToken),
                    HttpStatusCode.NotFound => new CallOutcome<T>(CallResult.NotFound),
                    HttpStatusCode.Conflict => new CallOutcome<T>(CallResult.NotReady),
                    _ when !response.IsSuccessStatusCode => CallOutcome<T>.Failed(await ProblemTrace.ReadAsync(response, cancellationToken)),
                    _ => await read(response),
                };
            },
            cancellationToken);
}

internal sealed record PlacementGoalBody(Guid LearningGoalId);

internal sealed record PlacementAnswerBody(
    int ResponseTimeMs,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Option = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<int>? Options = null);

internal sealed record PlacementBody(string Status, IReadOnlyList<PlacementQuestionBody> Questions)
{
    // Null when a question can't be shown. A status this version doesn't know offers nothing.
    public PlacementQuiz? ToQuiz()
    {
        var status = Status switch
        {
            "available" => PlacementStatus.Available,
            "started" => PlacementStatus.Started,
            "finished" => PlacementStatus.Finished,
            _ => PlacementStatus.Unavailable,
        };
        return Questions.All(question => question.Shows)
            ? new PlacementQuiz(status, [.. Questions.Select(question => question.ToQuestion(status == PlacementStatus.Finished))])
            : null;
    }
}

internal sealed record PlacementQuestionBody(
    Guid Id,
    Guid QuestionId,
    MarkdownText Text,
    IReadOnlyList<MarkdownText> Options,
    bool Answered,
    string? Type = null,
    Guid? DocumentId = null,
    PlacementResultBody? Result = null)
{
    [JsonIgnore]
    public bool Shows => !Text.IsBlank && Options.Count >= 2 && Options.All(option => !option.IsBlank)
        && (Result is null || Result.Chosen.Concat(Result.Answers).All(option => option >= 0 && option < Options.Count));

    // Before the end a result never leaves this class.
    public PlacementQuestion ToQuestion(bool finished) => new(
        Id, QuestionId, Type, Text, Options, Answered, DocumentId,
        finished && Result is { } result ? new PlacementResult(result.Correct, result.Chosen, result.Answers, result.Explanation) : null);
}

internal sealed record PlacementResultBody(IReadOnlyList<int> Chosen, IReadOnlyList<int> Answers, MarkdownText Explanation, bool? Correct = null);

// Source-generated for the trimmed browser app.
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, RespectRequiredConstructorParameters = true, RespectNullableAnnotations = true)]
[JsonSerializable(typeof(PlacementGoalBody))]
[JsonSerializable(typeof(PlacementAnswerBody))]
[JsonSerializable(typeof(PlacementBody))]
internal sealed partial class PlacementJson : JsonSerializerContext;