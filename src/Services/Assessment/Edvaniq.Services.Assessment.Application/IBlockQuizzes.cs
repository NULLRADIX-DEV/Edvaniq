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
}