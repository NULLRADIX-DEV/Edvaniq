using Edvaniq.Services.Assessment.Application;
using Edvaniq.Services.Assessment.Domain;

using Microsoft.EntityFrameworkCore;

using MySql.Data.MySqlClient;

namespace Edvaniq.Services.Assessment.Infrastructure;

// No query here mentions the owner: the filter of ServiceDbContext adds it to every one of them.
internal sealed class Attempts(AssessmentDbContext db) : IAttempts
{
    private const int DuplicateKey = 1062;
    private const int Deadlock = 1213;
    private const int DeadlockRetries = 2;

    public Task<bool> AsksTopicAsync(Guid topicId, CancellationToken cancellationToken) =>
        db.KnownTopics.AnyAsync(topic => topic.TopicId == topicId && !topic.Hidden, cancellationToken);

    public async Task<IReadOnlyList<Question>> QuestionsOfAsync(Guid topicId, CancellationToken cancellationToken) =>
        await db.DeliverableQuestions.AsNoTracking()
            .Where(question => question.TopicId == topicId)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyDictionary<Guid, DateTime>> LastAnsweredAsync(IReadOnlyCollection<Guid> topicIds, CancellationToken cancellationToken)
    {
        var answered = await db.Attempts.AsNoTracking()
            .Where(attempt => attempt.Answered && attempt.AnsweredAt != null && topicIds.Contains(attempt.TopicId))
            .GroupBy(attempt => attempt.QuestionId)
            .Select(group => new { QuestionId = group.Key, Last = group.Max(attempt => attempt.AnsweredAt!.Value) })
            .ToListAsync(cancellationToken);
        return answered.ToDictionary(entry => entry.QuestionId, entry => entry.Last);
    }

    public Task<Question?> FindQuestionAsync(Guid id, CancellationToken cancellationToken) =>
        db.Questions.AsNoTracking().FirstOrDefaultAsync(question => question.Id == id, cancellationToken);

    public Task<Attempt?> FindAsync(Guid id, CancellationToken cancellationToken) =>
        db.Attempts.FirstOrDefaultAsync(attempt => attempt.Id == id, cancellationToken);

    public async Task<IReadOnlyList<AnsweredAttempt>> AnsweredInAsync(
        Guid? blockId, IReadOnlyCollection<Guid> sessionIds, CancellationToken cancellationToken)
    {
        var kinds = blockId is { } block
            ? await db.BlockQuizzes.AsNoTracking()
                .Where(quiz => quiz.BlockId == block && quiz.Kind != BlockQuizKind.Placement)
                .ToDictionaryAsync(quiz => quiz.Id, quiz => quiz.Kind, cancellationToken)
            : [];
        var quizIds = kinds.Keys.ToList();
        if (quizIds.Count == 0 && sessionIds.Count == 0)
        {
            return [];
        }

        var answered = await db.Attempts.AsNoTracking()
            .Where(attempt => attempt.Answered
                && ((attempt.QuizId != null && quizIds.Contains(attempt.QuizId.Value))
                    || (attempt.SessionId != null && sessionIds.Contains(attempt.SessionId.Value))))
            .OrderBy(attempt => attempt.AnsweredAt)
            .ThenBy(attempt => attempt.Id)
            .ToListAsync(cancellationToken);
        return [.. answered.Select(attempt => new AnsweredAttempt(
            attempt, attempt.QuizId is { } quizId && kinds.TryGetValue(quizId, out var kind) ? kind : null))];
    }

    public async Task<IReadOnlyList<Mistake>> MistakesAsync(Guid learningGoalId, int limit, CancellationToken cancellationToken)
    {
        var questions = db.DeliverableQuestions
            .Where(question => db.KnownTopics.Any(topic => topic.TopicId == question.TopicId && topic.LearningGoalId == learningGoalId));
        var answers = await db.Attempts.AsNoTracking()
            .Where(attempt => attempt.Answered && attempt.AnsweredAt != null && !attempt.Placement)
            .Join(questions, attempt => attempt.QuestionId, question => question.Id, (attempt, question) => new
            {
                attempt.Id,
                attempt.QuestionId,
                attempt.TopicId,
                attempt.Correct,
                AnsweredAt = attempt.AnsweredAt!.Value,
                question.SavedAsCardAt,
            })
            .ToListAsync(cancellationToken);

        // Bounded by the retention: the last answer per question is picked here.
        return [.. answers
            .GroupBy(answer => answer.QuestionId)
            .Select(group => group.OrderByDescending(answer => answer.AnsweredAt).ThenByDescending(answer => answer.Id).First())
            .Where(last => last.Correct != true)
            .OrderByDescending(last => last.AnsweredAt)
            .ThenByDescending(last => last.Id)
            .Take(limit)
            .Select(last => new Mistake(last.QuestionId, last.TopicId, last.Id, last.AnsweredAt, last.SavedAsCardAt != null))];
    }

    public async Task<IReadOnlyList<(Attempt Attempt, Question Question)>?> ChecksOfAsync(
        Guid sessionId, Guid topicId, CancellationToken cancellationToken)
    {
        var checks = db.Attempts.Where(attempt => attempt.SessionId == sessionId && attempt.TopicId == topicId && attempt.CheckPosition != null);

        // Checked first, a set saved in between would look empty otherwise
        if (!await checks.AnyAsync(cancellationToken))
        {
            return null;
        }

        var rows = await db.AskedQuestions(checks)
            .AsNoTracking()
            .OrderBy(row => row.Attempt.CheckPosition)
            .ToListAsync(cancellationToken);
        return [.. rows.Select(row => (row.Attempt, row.Question))];
    }

    public async Task<bool> TryAddChecksAsync(IReadOnlyList<Attempt> checks, CancellationToken cancellationToken)
    {
        for (var retries = 0; ; retries++)
        {
            db.Attempts.AddRange(checks);
            try
            {
                await db.SaveChangesAsync(cancellationToken);
                return true;
            }
            catch (DbUpdateException exception) when (
                exception.InnerException is MySqlException { Number: DuplicateKey } duplicate
                && duplicate.Message.Contains(AssessmentDbContext.CheckIndex, StringComparison.Ordinal))
            {
                db.ChangeTracker.Clear();
                return false;
            }
            catch (DbUpdateException exception) when (
                exception.InnerException is MySqlException { Number: Deadlock } && retries < DeadlockRetries)
            {
                // MySQL rolled the whole save back
                db.ChangeTracker.Clear();
            }
        }
    }

    public void Add(Attempt attempt) => db.Attempts.Add(attempt);

    // Answered is a concurrency token, so the later of two answers updates no row. Its transaction rolls back with
    // the outbox row, and the tracker forgets it so the stored answer can be read.
    public async Task<bool> SaveAsync(CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateConcurrencyException)
        {
            db.ChangeTracker.Clear();
            return false;
        }
    }
}