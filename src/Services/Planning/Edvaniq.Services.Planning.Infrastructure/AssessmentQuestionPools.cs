using System.Net.Http.Json;
using System.Text.Json;

using Edvaniq.Services.Planning.Application;

using Microsoft.Extensions.Logging;

namespace Edvaniq.Services.Planning.Infrastructure;

// asks with the caller's own token and takes only the status Assessment names, never the count
public sealed partial class AssessmentQuestionPools(HttpClient http, ILogger<AssessmentQuestionPools> logger) : IQuestionPoolSource
{
    public static readonly Uri Address = new("https+http://assessment-api");

    public async Task<IReadOnlySet<Guid>?> ReadyTopicsAsync(CancellationToken cancellationToken)
    {
        try
        {
            var answer = await http.GetFromJsonAsync<PoolList>(
                new Uri("question-pools", UriKind.Relative), JsonSerializerOptions.Web, cancellationToken)
                ?? throw new InvalidDataException("Assessment answered without a body.");
            return answer.Topics.Where(topic => IsReady(topic.Status)).Select(topic => topic.TopicId).ToHashSet();
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // Type and status only: a message could name the address, a body could carry anything.
            LogUnavailable(exception.GetType().Name, (exception as HttpRequestException)?.StatusCode is { } status ? (int)status : null);
            return null;
        }
    }

    // The one place that reads Assessment's status names. Anything but "ready" (a newer status too) isn't ready.
    public static bool IsReady(string? status) => status == "ready";

    [LoggerMessage(EventId = PlanningLog.Queries.QuestionPoolsUnavailable, EventName = "QuestionPoolsUnavailable", Level = LogLevel.Warning, Message = "Assessment could not be asked for the question pools ({Error}, status {Status})")]
    private partial void LogUnavailable(string error, int? status);

    private sealed record PoolList(IReadOnlyList<TopicPool> Topics);

    private sealed record TopicPool(Guid TopicId, string? Status);
}