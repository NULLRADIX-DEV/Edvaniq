using Edvaniq.BuildingBlocks.Application;
using Edvaniq.Services.Flashcards.Contracts;
using Edvaniq.Services.Flashcards.Domain;

namespace Edvaniq.Services.Flashcards.Application;

// Rates a card once per number. Whatever comes in after that gets the stored answer back.
public sealed class CardReviews(IAnswers answers, IExamDates exams, IEventOutbox outbox, TimeProvider time)
{
    private const int Tries = 5;

    public async Task<Reviewed> ReviewAsync(Guid cardId, CardReview review, CancellationToken cancellationToken)
    {
        var examDate = await FindExamDateAsync(cardId, review, cancellationToken);
        for (var attempt = 1; attempt <= Tries; attempt++)
        {
            if (await TryReviewAsync(cardId, review, examDate, cancellationToken) is { } reviewed)
            {
                return reviewed;
            }
        }

        throw new InvalidOperationException($"The review of card {cardId} lost {Tries} times against another change.");
    }

    // Asked once and before the card is loaded, a retry keeps the date. A forgotten card comes back today anyway.
    private async Task<DateOnly?> FindExamDateAsync(Guid cardId, CardReview review, CancellationToken cancellationToken) =>
        review.Rating != Domain.CardRating.Again && await answers.FindGoalAsync(cardId, review.Number, cancellationToken) is { } goal
            ? await exams.FindAsync(goal, cancellationToken)
            : null;

    // Null if another request was first, its answer shows on the next try.
    private async Task<Reviewed?> TryReviewAsync(Guid cardId, CardReview review, DateOnly? examDate, CancellationToken cancellationToken)
    {
        if (await answers.FindCardAsync(cardId, cancellationToken) is not { } card)
        {
            return Reviewed.Fail(ReviewError.NotFound);
        }

        // Before anything else, a card paused in the meantime still gives its answer.
        if (await answers.FindAsync(cardId, review.Number, cancellationToken) is { } stored)
        {
            return new(stored, null);
        }

        if (review.Number != card.NextReviewNumber)
        {
            return Reviewed.Fail(review.Number < card.NextReviewNumber ? ReviewError.Expired : ReviewError.WrongNumber);
        }

        if (!await answers.IsLearnableAsync(cardId, cancellationToken))
        {
            return Reviewed.Fail(ReviewError.NotFound);
        }

        var answer = Answer.Give(card, review.Rating, review.ResponseTimeMs, review.SessionId, time.GetUtcNow().UtcDateTime, examDate);
        answers.Add(answer);
        outbox.Add(new CardReviewed(
            CardReviewed.CurrentVersion,
            answer.OwnerId,
            answer.TopicId,
            answer.CardId,
            answer.SessionId,
            answer.Id,
            answer.Correct,
            Difficulty: null,
            answer.ResponseTimeMs,
            Confidence: null,
            Mode.Practice,
            answer.AnsweredAt,
            (Contracts.CardRating)answer.Rating));
        return await answers.SaveAsync(cancellationToken) ? new(answer, null) : null;
    }
}

public sealed record CardReview(int Number, Domain.CardRating Rating, int ResponseTimeMs, Guid? SessionId);

public enum ReviewError
{
    NotFound,

    // Rated long ago, the answer is gone after its retention.
    Expired,
    WrongNumber,
}

public sealed record Reviewed(Answer? Answer, ReviewError? Error)
{
    public static Reviewed Fail(ReviewError error) => new(null, error);
}