using Edvaniq.Services.Assessment.Domain;

namespace Edvaniq.Services.Assessment.Application;

// The block quizzes of the current user. The owner filter keeps everyone else's out.
public interface IBlockQuizzes
{
    Task<BlockQuiz?> FindAsync(Guid blockId, BlockQuizKind kind, CancellationToken cancellationToken);

    // The quiz's attempts with their questions in a fixed order, flagged ones only if answered
    Task<IReadOnlyList<(Attempt Attempt, Question Question)>> QuestionsOfAsync(Guid quizId, CancellationToken cancellationToken);

    // Those of the ids that can be asked right now, in no order.
    Task<IReadOnlyList<Question>> DeliverableAsync(IReadOnlyCollection<Guid> questionIds, CancellationToken cancellationToken);

    // One save for both. False if the block already has one of this kind, then nothing is stored.
    Task<bool> TryAddAsync(BlockQuiz quiz, IReadOnlyList<Attempt> attempts, CancellationToken cancellationToken);

    // The short test with all its attempts, open for changes
    Task<(BlockQuiz Quiz, IReadOnlyList<Attempt> Attempts)?> PlacementAsync(Guid learningGoalId, CancellationToken cancellationToken);

    // False when another call changed or deleted a row first, read everything again
    Task<bool> TrySaveAsync(CancellationToken cancellationToken);
}

public static class BlockQuizQuestions
{
    // The user may have hidden a topic since, its open questions pause.
    public static async Task<IReadOnlyList<(Attempt Attempt, Question Question)>> QuestionsLeftAsync(
        this IBlockQuizzes quizzes, Guid quizId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(quizzes);
        var asked = await quizzes.QuestionsOfAsync(quizId, cancellationToken);
        var open = asked.Where(entry => !entry.Attempt.Answered).Select(entry => entry.Question.Id).ToList();
        var deliverable = (await quizzes.DeliverableAsync(open, cancellationToken)).Select(question => question.Id).ToHashSet();
        return [.. asked.Where(entry => entry.Attempt.Answered || deliverable.Contains(entry.Question.Id))];
    }
}