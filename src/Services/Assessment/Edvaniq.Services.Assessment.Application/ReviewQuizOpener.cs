using Edvaniq.BuildingBlocks.Application;
using Edvaniq.Services.Assessment.Domain;

namespace Edvaniq.Services.Assessment.Application;

// The questions of a review block: named mistakes first, then a few of each topic to refresh.
public sealed class ReviewQuizOpener(IBlockQuizzes quizzes, IAttempts attempts, ICurrentUser currentUser, TimeProvider time)
{
    // Named questions and refreshers together.
    public const int MaxSize = BlockQuizOpener.MaxSize;

    public async Task<OpenedReview> OpenAsync(
        Guid blockId, IReadOnlyCollection<Guid> questionIds, IReadOnlyList<RefreshTopic> refresh, CancellationToken cancellationToken)
    {
        if (await quizzes.FindAsync(blockId, BlockQuizKind.Review, cancellationToken) is { } existing)
        {
            return await OfAsync(existing, cancellationToken);
        }

        var now = time.GetUtcNow().UtcDateTime;
        var questions = await PickAsync(questionIds, refresh, now, cancellationToken);
        if (questions.Count == 0)
        {
            return new(ReviewOutcome.NoQuestions);
        }

        var quiz = BlockQuiz.CreateReview(currentUser.Id, blockId, now);
        if (await quizzes.TryAddAsync(quiz, Attempt.AskReview(quiz, questions, now), cancellationToken))
        {
            return await OfAsync(quiz, cancellationToken);
        }

        // Another call for the same block was first, its questions count.
        return await quizzes.FindAsync(blockId, BlockQuizKind.Review, cancellationToken) is { } winner
            ? await OfAsync(winner, cancellationToken)
            : throw new InvalidOperationException("A review lost against one for the same block that is gone.");
    }

    // Left out without a word, a foreign id must look like an unknown one.
    private async Task<List<Question>> PickAsync(
        IReadOnlyCollection<Guid> questionIds, IReadOnlyList<RefreshTopic> refresh, DateTime now, CancellationToken cancellationToken)
    {
        var found = (await quizzes.DeliverableAsync(questionIds, cancellationToken)).ToDictionary(question => question.Id);
        var picked = questionIds.Distinct().Where(found.ContainsKey).Select(id => found[id]).ToList();
        foreach (var topic in refresh)
        {
            if (!await attempts.AsksTopicAsync(topic.TopicId, cancellationToken))
            {
                continue;
            }

            var pool = (await attempts.QuestionsOfAsync(topic.TopicId, cancellationToken))
                .ExceptBy(picked.Select(question => question.Id), question => question.Id)
                .ToList();
            var lastAnswered = await attempts.LastAnsweredAsync([topic.TopicId], cancellationToken);
            picked.AddRange(QuestionSelection.Pick(pool, lastAnswered, topic.Count, now, Random.Shared).Questions);
        }

        return picked;
    }

    private async Task<OpenedReview> OfAsync(BlockQuiz quiz, CancellationToken cancellationToken)
    {
        // The user may have hidden a topic since, its open questions pause.
        var asked = await quizzes.QuestionsOfAsync(quiz.Id, cancellationToken);
        var open = asked.Where(entry => !entry.Attempt.Answered).Select(entry => entry.Question.Id).ToList();
        var deliverable = (await quizzes.DeliverableAsync(open, cancellationToken)).Select(question => question.Id).ToHashSet();
        var left = asked.Where(entry => entry.Attempt.Answered || deliverable.Contains(entry.Question.Id)).ToList();
        return left.Count == 0 ? new(ReviewOutcome.NoQuestions) : new(ReviewOutcome.Ready, quiz, left);
    }
}

// Up to this many questions of a topic whose mastery has decayed.
public sealed record RefreshTopic(Guid TopicId, int Count);

public enum ReviewOutcome
{
    Ready,
    NoQuestions,
}

public sealed record OpenedReview(
    ReviewOutcome Outcome, BlockQuiz? Quiz = null, IReadOnlyList<(Attempt Attempt, Question Question)>? Questions = null);