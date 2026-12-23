using Edvaniq.BuildingBlocks.Application;
using Edvaniq.BuildingBlocks.Infrastructure;
using Edvaniq.Services.Assessment.Application;
using Edvaniq.Services.Assessment.Contracts;
using Edvaniq.Services.Assessment.Domain;

using Microsoft.EntityFrameworkCore;

namespace Edvaniq.Services.Assessment.Infrastructure;

// Across all users on purpose, the Api never registers it
internal sealed class Reports(AssessmentDbContext db, IEventOutbox outbox, TimeProvider time) : IReports
{
    private const int MaxTries = 3;

    public async Task<IReadOnlyList<Report>> ListOpenAsync(CancellationToken cancellationToken) =>
        [.. (await Open(db).AsNoTracking()
            .OrderBy(question => question.FlaggedAt)
            .ThenBy(question => question.Id)
            .ToListAsync(cancellationToken))
            .Select(Report.Of)];

    public async Task<ReleaseResult> ReleaseAsync(Guid questionId, CancellationToken cancellationToken)
    {
        var released = await DecideAsync(questionId, ReportVerdict.Released, (question, decision) =>
        {
            Send(question, decision);
            question.Release();
            return Task.CompletedTask;
        }, cancellationToken);
        return released ? ReleaseResult.Released
            : await SendAgainAsync(questionId, cancellationToken) ? ReleaseResult.SentAgain
            : ReleaseResult.NoOpenReport;
    }

    public Task<bool> DeleteAsync(Guid questionId, CancellationToken cancellationToken) =>
        DecideAsync(questionId, ReportVerdict.Deleted, async (question, _) =>
        {
            db.Attempts.RemoveRange(await db.Attempts.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
                .Where(attempt => attempt.OwnerId == question.OwnerId && attempt.QuestionId == question.Id)
                .ToListAsync(cancellationToken));
            db.Questions.Remove(question);
        }, cancellationToken);

    internal static IQueryable<Question> Open(AssessmentDbContext db) =>
        db.Questions.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .Where(question => question.FlaggedAt != null && question.ReportHandledAt == null);

    // An older LearningEngine drops a release, hence the second chance
    private async Task<bool> SendAgainAsync(Guid questionId, CancellationToken cancellationToken)
    {
        db.ChangeTracker.Clear();
        var question = await db.Questions.IgnoreQueryFilters([ServiceDbContext.OwnerFilter]).AsNoTracking()
            .FirstOrDefaultAsync(question => question.Id == questionId && question.FlaggedAt == null, cancellationToken);
        var last = await db.ReportDecisions.IgnoreQueryFilters([ServiceDbContext.OwnerFilter]).AsNoTracking()
            .Where(decision => decision.ItemId == questionId && decision.Verdict == ReportVerdict.Released)
            .OrderByDescending(decision => decision.DecidedAt)
            .FirstOrDefaultAsync(cancellationToken);
        if (question is null || last is null)
        {
            return false;
        }

        Send(question, last);
        await db.SaveChangesAsync(cancellationToken);
        return true;
    }

    // Only a question with a topic can be flagged
    private void Send(Question question, ReportDecision release)
    {
        if (question.TopicId is { } topicId)
        {
            outbox.Add(new ItemFlagged(question.OwnerId, question.Id, topicId, release.FlaggedAt, release.DecidedAt));
        }
    }

    private async Task<bool> DecideAsync(
        Guid questionId, ReportVerdict verdict, Func<Question, ReportDecision, Task> apply, CancellationToken cancellationToken)
    {
        for (var tries = 1; ; tries++)
        {
            if (await Open(db).FirstOrDefaultAsync(question => question.Id == questionId, cancellationToken) is not { } question)
            {
                return false;
            }

            var decision = ReportDecision.Of(question, verdict, time.GetUtcNow().UtcDateTime);
            db.ReportDecisions.Add(decision);
            await apply(question, decision);
            try
            {
                await db.SaveChangesAsync(cancellationToken);
                return true;
            }
            catch (DbUpdateConcurrencyException) when (tries < MaxTries)
            {
                // The user answered or deleted something at the same time
                db.ChangeTracker.Clear();
            }
        }
    }
}