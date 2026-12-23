using Edvaniq.Services.Assessment.Domain;

namespace Edvaniq.Services.Assessment.Application;

// #450: hands a question answered wrong to Flashcards and marks it as saved. Asking again gives the same.
public sealed class QuestionCards(IAttempts attempts, IFlaggedQuestions questions, TimeProvider time)
{
    public async Task<CardContent> SaveAsync(Guid attemptId, CancellationToken cancellationToken)
    {
        if (await attempts.FindAsync(attemptId, cancellationToken) is not { } attempt)
        {
            return new(CardContentOutcome.NotFound);
        }

        if (attempt.Correct != false)
        {
            return new(CardContentOutcome.NotWrong);
        }

        while (true)
        {
            if (await questions.FindAsync(attempt.QuestionId, cancellationToken) is not { } question)
            {
                return new(CardContentOutcome.NotFound);
            }

            if (question.FlaggedAt is not null)
            {
                return new(CardContentOutcome.Flagged);
            }

            question.MarkSavedAsCard(time.GetUtcNow().UtcDateTime);

            // A flag or a deletion at the same time wins, the next look finds it.
            if (await questions.SaveAsync(cancellationToken))
            {
                return new(CardContentOutcome.Saved, question, question.TopicId ?? attempt.TopicId);
            }
        }
    }
}

public enum CardContentOutcome
{
    Saved,
    NotFound,

    // Still open or answered right.
    NotWrong,
    Flagged,
}

public sealed record CardContent(CardContentOutcome Outcome, Question? Question = null, Guid TopicId = default);