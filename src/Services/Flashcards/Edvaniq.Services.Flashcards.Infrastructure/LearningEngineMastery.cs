using System.Net.Http.Json;
using System.Text.Json;

using Edvaniq.Services.Flashcards.Application;

using Microsoft.Extensions.Logging;

namespace Edvaniq.Services.Flashcards.Infrastructure;

// GET /mastery of LearningEngine, the Api adds the caller's token.
public sealed partial class LearningEngineMastery(HttpClient http, ILogger<LearningEngineMastery> logger) : ITopicMastery
{
    public static readonly Uri Address = new("https+http://learningengine-api");

    public async Task<IReadOnlyDictionary<Guid, int>?> FindAsync(CancellationToken cancellationToken)
    {
        try
        {
            var list = await http.GetFromJsonAsync<MasteryList>(new Uri("mastery", UriKind.Relative), JsonSerializerOptions.Web, cancellationToken)
                ?? throw new InvalidDataException("LearningEngine answered without a body.");
            return list.Topics.ToDictionary(topic => topic.TopicId, topic => topic.Mastery);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // The type only, a message could name the address.
            LogUnavailable(exception.GetType().Name);
            return null;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "LearningEngine could not be asked for the mastery, cards are sorted without it ({Error})")]
    private partial void LogUnavailable(string error);

    private sealed record MasteryList
    {
        public required IReadOnlyList<TopicEntry> Topics { get; init; }
    }

    private sealed record TopicEntry
    {
        public required Guid TopicId { get; init; }

        public required int Mastery { get; init; }
    }
}