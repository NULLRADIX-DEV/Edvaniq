using Edvaniq.Services.Assessment.Application;
using Edvaniq.Services.Assessment.Domain;

using Microsoft.EntityFrameworkCore;

using MySql.Data.MySqlClient;

namespace Edvaniq.Services.Assessment.Infrastructure;

// Through the owner filter, so a block id only ever finds the caller's own quiz.
internal sealed class BlockQuizzes(AssessmentDbContext db) : IBlockQuizzes
{
    private const int DuplicateKey = 1062;
    private const int Deadlock = 1213;

    public Task<BlockQuiz?> FindAsync(Guid blockId, BlockQuizKind kind, CancellationToken cancellationToken) =>
        db.BlockQuizzes.AsNoTracking().FirstOrDefaultAsync(quiz => quiz.BlockId == blockId && quiz.Kind == kind, cancellationToken);

    public async Task<IReadOnlyList<(Attempt Attempt, Question Question)>> QuestionsOfAsync(Guid quizId, CancellationToken cancellationToken)
    {
        var rows = await db.AskedQuestions(db.Attempts.Where(attempt => attempt.QuizId == quizId))
            .AsNoTracking()
            .OrderBy(row => row.Attempt.Id)
            .ToListAsync(cancellationToken);
        return [.. rows.Select(row => (row.Attempt, row.Question))];
    }

    public async Task<IReadOnlyList<Question>> DeliverableAsync(IReadOnlyCollection<Guid> questionIds, CancellationToken cancellationToken) =>
        await db.DeliverableQuestions.AsNoTracking()
            .Where(question => questionIds.Contains(question.Id))
            .ToListAsync(cancellationToken);

    public async Task<bool> TryAddAsync(BlockQuiz quiz, IReadOnlyList<Attempt> attempts, CancellationToken cancellationToken)
    {
        db.BlockQuizzes.Add(quiz);
        db.Attempts.AddRange(attempts);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateException exception) when (exception.InnerException is MySqlException { Number: DuplicateKey })
        {
            // The unique index says another call for the block was first.
            db.ChangeTracker.Clear();
            return false;
        }
    }

    public async Task<(BlockQuiz Quiz, IReadOnlyList<Attempt> Attempts)?> PlacementAsync(Guid learningGoalId, CancellationToken cancellationToken)
    {
        var quiz = await db.BlockQuizzes
            .FirstOrDefaultAsync(entry => entry.BlockId == learningGoalId && entry.Kind == BlockQuizKind.Placement, cancellationToken);
        return quiz is null
            ? null
            : (quiz, await db.Attempts.Where(attempt => attempt.QuizId == quiz.Id).OrderBy(attempt => attempt.Id).ToListAsync(cancellationToken));
    }

    public async Task<bool> TrySaveAsync(CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateException exception) when (
            exception is DbUpdateConcurrencyException || exception.InnerException is MySqlException { Number: Deadlock })
        {
            db.ChangeTracker.Clear();
            return false;
        }
    }
}