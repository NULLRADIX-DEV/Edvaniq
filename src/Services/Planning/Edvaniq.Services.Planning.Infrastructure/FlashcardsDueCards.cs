using System.Net.Http.Json;
using System.Text.Json;

using Edvaniq.Services.Planning.Application;
using Edvaniq.Services.Planning.Domain;

using Microsoft.Extensions.Logging;

namespace Edvaniq.Services.Planning.Infrastructure;

// never /cards/today, it can ask Planning back for the budget
public sealed partial class FlashcardsDueCards(HttpClient http, ILogger<FlashcardsDueCards> logger) : ICardSource
{
    public static readonly Uri Address = new("https+http://flashcards-api");

    public async Task<DueCards?> DueAsync(CancellationToken cancellationToken)
    {
        try
        {
            var answer = await http.GetFromJsonAsync<DueList>(
                new Uri("cards/due", UriKind.Relative), JsonSerializerOptions.Web, cancellationToken)
                ?? throw new InvalidDataException("Flashcards answered without a body.");
            return new DueCards([.. answer.Topics.Select(topic => new DueCardsOfTopic(topic.TopicId, topic.DueCards, topic.NewCards))], answer.NewCardsLeft);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // type and status only, a message could name the address
            LogUnavailable(exception.GetType().Name, (exception as HttpRequestException)?.StatusCode is { } status ? (int)status : null);
            return null;
        }
    }

    [LoggerMessage(EventId = PlanningLog.Queries.CardsUnavailable, EventName = "CardsUnavailable", Level = LogLevel.Warning, Message = "Flashcards could not be asked for the due cards ({Error}, status {Status})")]
    private partial void LogUnavailable(string error, int? status);

    private sealed record DueList(IReadOnlyList<DueTopic> Topics, int NewCardsLeft);

    private sealed record DueTopic(Guid TopicId, int DueCards, int NewCards);
}