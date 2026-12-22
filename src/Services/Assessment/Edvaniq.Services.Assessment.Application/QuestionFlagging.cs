using Edvaniq.BuildingBlocks.Application;
using Edvaniq.Services.Assessment.Contracts;

namespace Edvaniq.Services.Assessment.Application;

// Pauses a question for its user and sends ItemFlagged once, in the same save
public sealed class QuestionFlagging(IFlaggedQuestions questions, IEventOutbox outbox, TimeProvider time)
{
    // False for a question the user doesn't have or one without a topic
    public async Task<bool> FlagAsync(Guid questionId, CancellationToken cancellationToken)
    {
        if (await questions.FindAsync(questionId, cancellationToken) is not { TopicId: { } topicId } question)
        {
            return false;
        }

        if (question.Flag(time.GetUtcNow().UtcDateTime))
        {
            outbox.Add(new ItemFlagged(question.OwnerId, question.Id, topicId, question.FlaggedAt!.Value));

            // Losing to a flag at the same time is fine, that one sent the event.
            await questions.SaveAsync(cancellationToken);
        }

        return true;
    }
}