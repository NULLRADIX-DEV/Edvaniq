using System.Net.Http.Json;
using System.Text.Json;

using Edvaniq.Services.Planning.Application;

using Microsoft.Extensions.Logging;

namespace Edvaniq.Services.Planning.Infrastructure;

// LearningEngine decides which topics have decayed, there is no threshold here
public sealed partial class LearningEngineDecayedTopics(HttpClient http, ILogger<LearningEngineDecayedTopics> logger) : IDecayedTopicSource
{
    public async Task<IReadOnlyList<Guid>?> OfGoalAsync(Guid learningGoalId, CancellationToken cancellationToken)
    {
        try
        {
            var answer = await http.GetFromJsonAsync<DecayedList>(
                new Uri($"mastery/decayed?learningGoalId={learningGoalId}", UriKind.Relative), JsonSerializerOptions.Web, cancellationToken)
                ?? throw new InvalidDataException("LearningEngine answered without a body.");
            return [.. answer.Topics.Select(topic => topic.TopicId)];
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // type and status only, a message could name the address
            LogUnavailable(exception.GetType().Name, (exception as HttpRequestException)?.StatusCode is { } status ? (int)status : null);
            return null;
        }
    }

    [LoggerMessage(EventId = PlanningLog.Queries.DecayedUnavailable, EventName = "DecayedUnavailable", Level = LogLevel.Warning, Message = "LearningEngine could not be asked for the decayed topics ({Error}, status {Status})")]
    private partial void LogUnavailable(string error, int? status);

    private sealed record DecayedList(IReadOnlyList<DecayedTopic> Topics);

    private sealed record DecayedTopic(Guid TopicId);
}