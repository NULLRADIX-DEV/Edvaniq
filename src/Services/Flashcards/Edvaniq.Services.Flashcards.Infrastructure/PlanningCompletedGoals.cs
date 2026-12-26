using System.Net.Http.Json;

using Edvaniq.Services.Flashcards.Application;

using Microsoft.Extensions.Logging;

namespace Edvaniq.Services.Flashcards.Infrastructure;

// GET /learning-goals/completed of Planning, the Api adds the caller's token.
public sealed partial class PlanningCompletedGoals(HttpClient http, ILogger<PlanningCompletedGoals> logger) : ICompletedGoals
{
    public async Task<IReadOnlyCollection<Guid>?> FindAsync(CancellationToken cancellationToken)
    {
        try
        {
            return await http.GetFromJsonAsync<List<Guid>>(new Uri("learning-goals/completed", UriKind.Relative), cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // The type only, a message could name the address.
            LogUnavailable(exception.GetType().Name);
            return null;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Planning could not be asked for the completed goals, their cards stay in ({Error})")]
    private partial void LogUnavailable(string error);
}