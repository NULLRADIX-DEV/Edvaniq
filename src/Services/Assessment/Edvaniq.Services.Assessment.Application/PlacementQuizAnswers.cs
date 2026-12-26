using Edvaniq.BuildingBlocks.Application;
using Edvaniq.Services.Assessment.Contracts;
using Edvaniq.Services.Assessment.Domain;

namespace Edvaniq.Services.Assessment.Application;

// Answers in a short test stay without effect until it is finished
public sealed class PlacementQuizAnswers(IBlockQuizzes quizzes, IAttempts attempts, IEventOutbox outbox, TimeProvider time)
{
    private const int MaxTries = 5;

    // The first answer counts, any later one is fine too and changes nothing
    public async Task<PlacementAnswerOutcome> AnswerAsync(
        Guid attemptId, IReadOnlyCollection<int> chosen, int responseTimeMs, CancellationToken cancellationToken)
    {
        for (var tries = 0; tries < MaxTries; tries++)
        {
            if (await attempts.FindAsync(attemptId, cancellationToken) is not { Placement: true } attempt
                || await attempts.FindQuestionAsync(attempt.QuestionId, cancellationToken) is not { } question)
            {
                return PlacementAnswerOutcome.NotFound;
            }

            if (attempt.Answered)
            {
                return PlacementAnswerOutcome.Stored;
            }

            if (attempt.Finished)
            {
                return PlacementAnswerOutcome.Finished;
            }

            if (!Attempt.IsChoice(question, chosen))
            {
                return PlacementAnswerOutcome.InvalidOption;
            }

            attempt.Answer(question, chosen, responseTimeMs, time.GetUtcNow().UtcDateTime);
            if (await quizzes.TrySaveAsync(cancellationToken))
            {
                return PlacementAnswerOutcome.Stored;
            }
        }

        throw new InvalidOperationException("An answer in a short test kept losing against other calls.");
    }

    // Writes every attempt, an answer or a deletion in between makes it start over
    public async Task<PlacementFinishOutcome> FinishAsync(Guid learningGoalId, CancellationToken cancellationToken)
    {
        for (var tries = 0; tries < MaxTries; tries++)
        {
            if (await quizzes.PlacementAsync(learningGoalId, cancellationToken) is not var (quiz, asked))
            {
                return PlacementFinishOutcome.NotFound;
            }

            if (quiz.FinishedAt is not null)
            {
                return PlacementFinishOutcome.Finished;
            }

            if (!asked.Any(attempt => attempt.Answered))
            {
                return PlacementFinishOutcome.NothingAnswered;
            }

            var questions = (await quizzes.QuestionsOfAsync(quiz.Id, cancellationToken)).ToDictionary(entry => entry.Attempt.Id, entry => entry.Question);
            quiz.Finish(time.GetUtcNow().UtcDateTime);
            foreach (var attempt in asked)
            {
                attempt.Finish();
                if (attempt.Answered && questions.TryGetValue(attempt.Id, out var question))
                {
                    outbox.Add(Quiz.Record(attempt, question, Mode.Placement));
                }
            }

            if (await quizzes.TrySaveAsync(cancellationToken))
            {
                return PlacementFinishOutcome.Finished;
            }
        }

        throw new InvalidOperationException("Finishing a short test kept losing against other calls.");
    }
}

public enum PlacementAnswerOutcome
{
    Stored,
    NotFound,
    InvalidOption,
    Finished,
}

public enum PlacementFinishOutcome
{
    Finished,
    NotFound,
    NothingAnswered,
}