using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using Edvaniq.Services.Flashcards.Application;

using Microsoft.Extensions.Logging;

namespace Edvaniq.Services.Flashcards.Infrastructure;

// GET /learning-goals/{id}/profile of Planning, the Api adds the caller's token.
public sealed partial class PlanningExamDates(HttpClient http, ILogger<PlanningExamDates> logger) : IExamDates
{
    public static readonly Uri Address = new("https+http://planning-api");

    // All tries together, the user waits for the next card.
    public static readonly TimeSpan TotalTimeout = TimeSpan.FromSeconds(2);

    public async Task<DateOnly?> FindAsync(Guid learningGoalId, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await http.GetAsync(new Uri($"learning-goals/{learningGoalId}/profile", UriKind.Relative), cancellationToken);
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return null;
            }

            response.EnsureSuccessStatusCode();
            var goal = await response.Content.ReadFromJsonAsync<Goal>(JsonSerializerOptions.Web, cancellationToken)
                ?? throw new InvalidDataException("Planning answered without a goal.");
            return goal.ExamDate;
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // The type only, a message could name the address.
            LogUnavailable(exception.GetType().Name);
            return null;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Planning could not be asked for the exam date, the card is scheduled without it ({Error})")]
    private partial void LogUnavailable(string error);

    // Required, an answer without the field must not pass as a goal without an exam.
    private sealed record Goal
    {
        public required DateOnly? ExamDate { get; init; }
    }
}