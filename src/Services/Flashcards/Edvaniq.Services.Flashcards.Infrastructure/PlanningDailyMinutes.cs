using System.Net.Http.Json;
using System.Text.Json;

using Edvaniq.Services.Flashcards.Application;

using Microsoft.Extensions.Logging;

namespace Edvaniq.Services.Flashcards.Infrastructure;

// GET /daily-budget of Planning, the Api adds the caller's token.
public sealed partial class PlanningDailyMinutes(HttpClient http, ILogger<PlanningDailyMinutes> logger) : IDailyMinutes
{
    public async Task<int?> FindAsync(DayOfWeek day, CancellationToken cancellationToken)
    {
        try
        {
            var budget = await http.GetFromJsonAsync<JsonElement>(new Uri("daily-budget", UriKind.Relative), cancellationToken);
            return budget.GetProperty(JsonNamingPolicy.CamelCase.ConvertName(day.ToString())).GetInt32();
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // The type only, a message could name the address.
            LogUnavailable(exception.GetType().Name);
            return null;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Planning could not be asked for the daily budget, the default is used ({Error})")]
    private partial void LogUnavailable(string error);
}