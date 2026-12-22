using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using Edvaniq.Services.Flashcards.Application;

using Microsoft.Extensions.Logging;

namespace Edvaniq.Services.Flashcards.Infrastructure;

// GET /topics/{id} of Knowledge, the Api adds the caller's token.
public sealed partial class KnowledgeTopicSource(HttpClient http, TimeProvider time, ILogger<KnowledgeTopicSource> logger) : ITopicSource
{
    public static readonly Uri Address = new("https+http://knowledge-api");

    // Shorter than the gateway waits, or the user would see its timeout.
    public static readonly TimeSpan TotalTimeout = TimeSpan.FromSeconds(5);

    public async Task<TopicState?> FindAsync(Guid topicId, CancellationToken cancellationToken)
    {
        var asOf = time.GetUtcNow().UtcDateTime;
        try
        {
            using var response = await http.GetAsync(new Uri($"topics/{topicId}", UriKind.Relative), cancellationToken);
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return null;
            }

            response.EnsureSuccessStatusCode();
            var topic = await response.Content.ReadFromJsonAsync<Topic>(JsonSerializerOptions.Web, cancellationToken)
                ?? throw new InvalidDataException("Knowledge answered without a topic.");
            return new TopicState(topicId, topic.LearningGoalId, topic.Hidden, asOf);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // The type only, a message could name the address.
            LogUnavailable(exception.GetType().Name);
            throw new TopicSourceUnavailableException(exception);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Knowledge could not be asked for a topic ({Error})")]
    private partial void LogUnavailable(string error);

    // Required, an answer without them must not pass as an empty goal.
    private sealed record Topic
    {
        public required Guid LearningGoalId { get; init; }

        public required bool Hidden { get; init; }
    }
}