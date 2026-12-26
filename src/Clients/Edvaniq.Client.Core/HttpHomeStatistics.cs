using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Edvaniq.Client.Core;

// Asks the gateway through the web host, only with a login
public sealed class HttpHomeStatistics(HttpClient http) : IHomeStatistics
{
    public const string Path = "api/statistics";

    public Task<CallOutcome<HomeStatistics>> GetAsync(CancellationToken cancellationToken = default) =>
        HostCall.GuardAsync(
            async () =>
            {
                using var response = await http.GetAsync(Path, cancellationToken);
                if (response.StatusCode == HttpStatusCode.Unauthorized)
                {
                    return CallOutcome<HomeStatistics>.SignedOut;
                }

                if (response.StatusCode == HttpStatusCode.TooManyRequests)
                {
                    return await LimitAnswer.ReadAsync<HomeStatistics>(response, cancellationToken);
                }

                if (!response.IsSuccessStatusCode)
                {
                    return CallOutcome<HomeStatistics>.Failed(await ProblemTrace.ReadAsync(response, cancellationToken));
                }

                return await response.Content.ReadFromJsonAsync(StatisticsJson.Default.StatisticsBody, cancellationToken) is { } body
                    ? CallOutcome<HomeStatistics>.Ok(new HomeStatistics(body.ActiveTime, body.Learning?.ToNumbers()))
                    : CallOutcome<HomeStatistics>.Failed();
            },
            cancellationToken);
}

internal sealed record StatisticsBody(StudyTime? ActiveTime, LearningNumbersBody? Learning);

internal sealed record LearningNumbersBody(
    int AnsweredQuestions, IReadOnlyList<MasteryEntryBody> Strongest, IReadOnlyList<MasteryEntryBody> Weakest, int? AccuracyPercent = null)
{
    public LearningNumbers ToNumbers() => new(
        AnsweredQuestions,
        AccuracyPercent,
        [.. Strongest.Select(topic => topic.ToProgress())],
        [.. Weakest.Select(topic => topic.ToProgress())]);
}

// Source-generated for the trimmed browser app. An answer without one of the two parts fails.
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, RespectRequiredConstructorParameters = true)]
[JsonSerializable(typeof(StatisticsBody))]
internal sealed partial class StatisticsJson : JsonSerializerContext;