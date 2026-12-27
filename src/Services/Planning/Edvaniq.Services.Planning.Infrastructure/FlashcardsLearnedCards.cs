using System.Net.Http.Json;
using System.Text.Json;

using Edvaniq.Services.Planning.Application;
using Edvaniq.Services.Planning.Domain;

using Microsoft.Extensions.Logging;

namespace Edvaniq.Services.Planning.Infrastructure;

// only /cards/learned, /cards/today can ask Planning back for the budget
public sealed partial class FlashcardsLearnedCards(HttpClient http, ILogger<FlashcardsLearnedCards> logger) : ILearnedCards
{
    public async Task<LearnedCards?> InSessionsAsync(IReadOnlyCollection<Guid> sessionIds, CancellationToken cancellationToken)
    {
        var query = string.Join('&', sessionIds.Select(id => $"sessionId={id}"));
        try
        {
            var answer = await http.GetFromJsonAsync<Learned>(
                new Uri($"cards/learned?{query}", UriKind.Relative), JsonSerializerOptions.Web, cancellationToken)
                ?? throw new InvalidDataException("Flashcards answered without a body.");
            return new LearnedCards(answer.Cards, answer.Reviews, answer.LastReviewedAt);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // type and status only, a message could name the address
            LogUnavailable(exception.GetType().Name, (exception as HttpRequestException)?.StatusCode is { } status ? (int)status : null);
            return null;
        }
    }

    [LoggerMessage(EventId = PlanningLog.Queries.LearnedCardsUnavailable, EventName = "LearnedCardsUnavailable", Level = LogLevel.Warning, Message = "Flashcards could not be asked for the learned cards ({Error}, status {Status})")]
    private partial void LogUnavailable(string error, int? status);

    private sealed record Learned(int Cards, int Reviews, DateTime? LastReviewedAt);
}