using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Edvaniq.Client.Core;

// Talks to Planning through the web host, which wants a login. The HttpClient carries the base address of the host and
// keeps the session cookie.
public sealed class HttpLearningGoals(HttpClient http) : ILearningGoals
{
    public const string Path = "api/planning/learning-goals";

    public Task<CallOutcome<IReadOnlyList<LearningGoalInfo>>> ListAsync(CancellationToken cancellationToken = default) =>
        HostCall.GuardAsync(
            async () =>
            {
                using var response = await http.GetAsync(Path, cancellationToken);
                if (response.StatusCode == HttpStatusCode.Unauthorized)
                {
                    return CallOutcome<IReadOnlyList<LearningGoalInfo>>.SignedOut;
                }

                if (response.StatusCode == HttpStatusCode.TooManyRequests)
                {
                    return await LimitAnswer.ReadAsync<IReadOnlyList<LearningGoalInfo>>(response, cancellationToken);
                }

                if (!response.IsSuccessStatusCode)
                {
                    return CallOutcome<IReadOnlyList<LearningGoalInfo>>.Failed(await ProblemTrace.ReadAsync(response, cancellationToken));
                }

                return await response.Content.ReadFromJsonAsync(GoalJson.Default.IReadOnlyListLearningGoalInfo, cancellationToken) is { } goals
                    ? CallOutcome<IReadOnlyList<LearningGoalInfo>>.Ok(goals)
                    : CallOutcome<IReadOnlyList<LearningGoalInfo>>.Failed();
            },
            cancellationToken);

    public Task<CallOutcome<LearningGoalInfo>> CreateAsync(NewLearningGoal goal, CancellationToken cancellationToken = default) =>
        OneAsync(() => http.PostAsJsonAsync(Path, goal, GoalJson.Default.NewLearningGoal, cancellationToken), cancellationToken);

    public Task<CallOutcome<LearningGoalInfo>> GetAsync(Guid id, CancellationToken cancellationToken = default) =>
        OneAsync(() => http.GetAsync($"{Path}/{id}", cancellationToken), cancellationToken);

    public Task<CallOutcome<LearningGoalInfo>> ChangeAsync(Guid id, EditedLearningGoal goal, CancellationToken cancellationToken = default) =>
        OneAsync(() => http.PutAsJsonAsync($"{Path}/{id}", goal, GoalJson.Default.EditedLearningGoal, cancellationToken), cancellationToken);

    public Task<CallOutcome<LearningGoalInfo>> CompleteAsync(Guid id, CancellationToken cancellationToken = default) =>
        OneAsync(() => http.PutAsync($"{Path}/{id}/completed", null, cancellationToken), cancellationToken);

    public Task<CallOutcome<bool>> DeleteAsync(Guid id, bool? deleteOwnCards = null, CancellationToken cancellationToken = default) =>
        HostCall.GuardAsync(
            async () =>
            {
                var choice = deleteOwnCards is { } own ? $"?deleteOwnCards={(own ? "true" : "false")}" : "";
                using var response = await http.DeleteAsync($"{Path}/{id}{choice}", cancellationToken);
                return response.StatusCode switch
                {
                    HttpStatusCode.NoContent or HttpStatusCode.NotFound => CallOutcome<bool>.Ok(true),
                    HttpStatusCode.Unauthorized => CallOutcome<bool>.SignedOut,
                    HttpStatusCode.TooManyRequests => await LimitAnswer.ReadAsync<bool>(response, cancellationToken),
                    _ => CallOutcome<bool>.Failed(await ProblemTrace.ReadAsync(response, cancellationToken)),
                };
            },
            cancellationToken);

    // Every other call about one goal is answered with that goal.
    private static Task<CallOutcome<LearningGoalInfo>> OneAsync(Func<Task<HttpResponseMessage>> call, CancellationToken cancellationToken) =>
        HostCall.GuardAsync(
            async () =>
            {
                using var response = await call();
                switch (response.StatusCode)
                {
                    case HttpStatusCode.Unauthorized:
                        return CallOutcome<LearningGoalInfo>.SignedOut;
                    case HttpStatusCode.TooManyRequests:
                        return await LimitAnswer.ReadAsync<LearningGoalInfo>(response, cancellationToken);
                    case HttpStatusCode.BadRequest:
                        var (fields, traceId) = await FieldErrors.ReadAsync(response, LearningGoalValues.Fields.All, cancellationToken);
                        return fields.Count > 0
                            ? new CallOutcome<LearningGoalInfo>(CallResult.Rejected, FieldErrors: fields, Messages: [.. fields.Values])
                            : CallOutcome<LearningGoalInfo>.Failed(traceId);
                    case HttpStatusCode.NotFound:
                        return new CallOutcome<LearningGoalInfo>(CallResult.NotFound);
                    case HttpStatusCode.Conflict:
                        return new CallOutcome<LearningGoalInfo>(CallResult.Conflict);
                    case var _ when !response.IsSuccessStatusCode:
                        return CallOutcome<LearningGoalInfo>.Failed(await ProblemTrace.ReadAsync(response, cancellationToken));
                }

                return await response.Content.ReadFromJsonAsync(GoalJson.Default.LearningGoalInfo, cancellationToken) is { } stored
                    ? CallOutcome<LearningGoalInfo>.Ok(stored)
                    : CallOutcome<LearningGoalInfo>.Failed();
            },
            cancellationToken);
}

// Source-generated for the trimmed browser app. A goal without its id, kind or name fails.
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, RespectRequiredConstructorParameters = true)]
[JsonSerializable(typeof(IReadOnlyList<LearningGoalInfo>))]
[JsonSerializable(typeof(LearningGoalInfo))]
[JsonSerializable(typeof(NewLearningGoal))]
[JsonSerializable(typeof(EditedLearningGoal))]
internal sealed partial class GoalJson : JsonSerializerContext;