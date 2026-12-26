using System.Net.Http.Json;
using System.Text.Json;

using Edvaniq.Services.Content.Application;

using Microsoft.Extensions.Logging;

namespace Edvaniq.Services.Content.Infrastructure;

public sealed partial class FlashcardsCardFronts(HttpClient http, ILogger<FlashcardsCardFronts> logger) : ICardFronts
{
    public static readonly Uri Address = new("https+http://flashcards-api");

    public async Task<IReadOnlyList<string>> OfTopicAsync(Guid topicId, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await http.GetAsync(new Uri($"internal/topics/{topicId}/card-fronts", UriKind.Relative), cancellationToken);
            response.EnsureSuccessStatusCode();
            var answer = await response.Content.ReadFromJsonAsync<Answer>(JsonSerializerOptions.Web, cancellationToken);
            return answer?.Fronts ?? throw new InvalidDataException("Flashcards answered without fronts.");
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // The type only, a message could name the address
            LogUnavailable(exception.GetType().Name);
            throw new CardFrontsUnavailableException(exception);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Flashcards could not be asked for the cards of a topic ({Error})")]
    private partial void LogUnavailable(string error);

    private sealed record Answer(IReadOnlyList<string>? Fronts);
}