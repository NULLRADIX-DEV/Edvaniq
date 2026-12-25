using Edvaniq.BuildingBlocks.Application;
using Edvaniq.Services.Assessment.Contracts;
using Edvaniq.Services.Assessment.Domain;

using Microsoft.Extensions.Logging;

namespace Edvaniq.Services.Assessment.Application;

// Pauses a question for its user and sends ItemFlagged once, in the same save
public sealed partial class QuestionFlagging(
    IFlaggedQuestions questions, IEventOutbox outbox, TimeProvider time, ILogger<QuestionFlagging> logger)
{
    // False for a question the user doesn't have or one without a topic
    public async Task<bool> FlagAsync(Guid questionId, ReportReason? reason, CancellationToken cancellationToken)
    {
        if (await questions.FindAsync(questionId, cancellationToken) is not { TopicId: { } topicId } question)
        {
            return false;
        }

        var releasedAt = await questions.LastReleaseAsync(questionId, cancellationToken);
        if (question.Flag(time.GetUtcNow().UtcDateTime, reason, releasedAt))
        {
            outbox.Add(new ItemFlagged(question.OwnerId, question.Id, topicId, question.FlaggedAt!.Value));

            // Losing to a flag at the same time is fine, that one sent the event.
            if (await questions.SaveAsync(cancellationToken))
            {
                LogReceived();
            }
        }

        return true;
    }

    // Tells the team to look, so it names neither the question nor the user.
    [LoggerMessage(EventId = 34200, EventName = "ReportReceived", Level = LogLevel.Information, Message = "A question was reported")]
    private partial void LogReceived();
}