using Edvaniq.BuildingBlocks.Application;
using Edvaniq.Services.Assessment.Domain;

namespace Edvaniq.Services.Assessment.Application;

// The short test of a learning goal, rules in docs/spec/modes.md#einstufung
public sealed class PlacementQuizOpener(
    IBlockQuizzes quizzes, IQuestionPools pools, IAttempts attempts, ICurrentUser currentUser, TimeProvider time)
{
    public const int QuestionsPerTopic = 2;

    // Beyond this many topics each gets one question, two would make the test too long
    public const int MaxTopicsWithTwo = 10;

    public static int PerTopic(int topics) => topics > MaxTopicsWithTwo ? 1 : QuestionsPerTopic;

    public static bool IsAvailable(IReadOnlyList<TopicPool>? topLevel) =>
        topLevel is { Count: > 0 } && topLevel.All(pool => QuestionPool.IsReady(pool.Questions));

    // Never starts one
    public async Task<PlacementQuiz> FindAsync(Guid learningGoalId, CancellationToken cancellationToken)
    {
        if (await quizzes.FindAsync(learningGoalId, BlockQuizKind.Placement, cancellationToken) is { } existing)
        {
            return await OfAsync(existing, cancellationToken);
        }

        return new(IsAvailable(await pools.ListTopLevelAsync(learningGoalId, cancellationToken))
            ? PlacementStatus.Available
            : PlacementStatus.Unavailable);
    }

    // Once started the questions stay the same, however the pools change
    public async Task<PlacementQuiz> OpenAsync(Guid learningGoalId, CancellationToken cancellationToken)
    {
        if (await quizzes.FindAsync(learningGoalId, BlockQuizKind.Placement, cancellationToken) is { } existing)
        {
            return await OfAsync(existing, cancellationToken);
        }

        var topLevel = await pools.ListTopLevelAsync(learningGoalId, cancellationToken);
        if (!IsAvailable(topLevel))
        {
            return new(PlacementStatus.Unavailable);
        }

        var now = time.GetUtcNow().UtcDateTime;
        var questions = await PickAsync([.. topLevel!.Select(pool => pool.TopicId)], now, cancellationToken);
        if (questions.Count == 0)
        {
            return new(PlacementStatus.Unavailable);
        }

        var quiz = BlockQuiz.CreatePlacement(currentUser.Id, learningGoalId, now);
        if (await quizzes.TryAddAsync(quiz, Attempt.AskPlacement(quiz, questions, now), cancellationToken))
        {
            return await OfAsync(quiz, cancellationToken);
        }

        // Another call was first, its questions count.
        return await quizzes.FindAsync(learningGoalId, BlockQuizKind.Placement, cancellationToken) is { } winner
            ? await OfAsync(winner, cancellationToken)
            : throw new InvalidOperationException("A short test lost against one for the same goal that is gone.");
    }

    private async Task<List<Question>> PickAsync(List<Guid> topicIds, DateTime now, CancellationToken cancellationToken)
    {
        var lastAnswered = await attempts.LastAnsweredAsync(topicIds, cancellationToken);
        var picked = new List<Question>();
        foreach (var topicId in topicIds)
        {
            var pool = await attempts.QuestionsOfAsync(topicId, cancellationToken);
            picked.AddRange(QuestionSelection.Pick(pool, lastAnswered, PerTopic(topicIds.Count), now, Random.Shared).Questions);
        }

        return picked;
    }

    // Lost questions are never replaced, a test without any left is not there
    private async Task<PlacementQuiz> OfAsync(BlockQuiz quiz, CancellationToken cancellationToken) =>
        (await quizzes.QuestionsLeftAsync(quiz.Id, cancellationToken), quiz.FinishedAt) switch
        {
            (var left, not null) => new(PlacementStatus.Finished, left),
            ({ Count: > 0 } left, null) => new(PlacementStatus.Started, left),
            _ => new(PlacementStatus.Unavailable),
        };
}

public enum PlacementStatus
{
    Unavailable,
    Available,
    Started,
    Finished,
}

public sealed record PlacementQuiz(PlacementStatus Status, IReadOnlyList<(Attempt Attempt, Question Question)>? Questions = null);