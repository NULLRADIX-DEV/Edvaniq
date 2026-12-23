using System.Net.Http.Json;
using System.Text.Json;

using Edvaniq.Services.Planning.Application;
using Edvaniq.Services.Planning.Domain;

using Microsoft.Extensions.Logging;

namespace Edvaniq.Services.Planning.Infrastructure;

// asks for as many as one review can hold
public sealed partial class AssessmentMistakes(HttpClient http, ILogger<AssessmentMistakes> logger) : IMistakeSource
{
    public async Task<IReadOnlyList<Mistake>?> OfGoalAsync(Guid learningGoalId, CancellationToken cancellationToken)
    {
        try
        {
            var answer = await http.GetFromJsonAsync<MistakeList>(
                new Uri($"answers/mistakes?learningGoalId={learningGoalId}&limit={ReviewSelection.MaxQuestions}", UriKind.Relative), JsonSerializerOptions.Web, cancellationToken)
                ?? throw new InvalidDataException("Assessment answered without a body.");
            return [.. answer.Questions.Select(question => new Mistake(question.QuestionId, question.TopicId, question.SavedAsCard))];
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // type and status only, a message could name the address
            LogUnavailable(exception.GetType().Name, (exception as HttpRequestException)?.StatusCode is { } status ? (int)status : null);
            return null;
        }
    }

    [LoggerMessage(EventId = PlanningLog.Queries.MistakesUnavailable, EventName = "MistakesUnavailable", Level = LogLevel.Warning, Message = "Assessment could not be asked for the latest mistakes ({Error}, status {Status})")]
    private partial void LogUnavailable(string error, int? status);

    private sealed record MistakeList(IReadOnlyList<WrongQuestion> Questions);

    private sealed record WrongQuestion(Guid QuestionId, Guid TopicId, bool SavedAsCard);
}