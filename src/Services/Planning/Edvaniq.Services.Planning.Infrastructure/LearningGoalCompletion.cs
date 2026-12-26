using Edvaniq.Services.Planning.Application;
using Edvaniq.Services.Planning.Domain;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Edvaniq.Services.Planning.Infrastructure;

internal sealed class LearningGoalCompletion(
    PlanningDbContext db, GoalChanges changes, TimeProvider time, ILogger<LearningGoalCompletion> logger) : ILearningGoalCompletion
{
    public Task<(LearningGoal? Goal, bool Completed)> CompleteAsync(Guid learningGoalId, CancellationToken cancellationToken) =>
        changes.RetryAsync<(LearningGoal?, bool)>(async () =>
        {
            if (await db.LearningGoals.FirstOrDefaultAsync(goal => goal.Id == learningGoalId && goal.Name != null, cancellationToken) is not { } goal)
            {
                return (null, false);
            }

            if (!goal.Complete(time.GetUtcNow().UtcDateTime))
            {
                return (goal, false);
            }

            var session = await changes.AbortSessionAsync(goal.OwnerId, goal.Id, cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
            if (session is { } ended)
            {
                PlanningLog.SessionAbortedGoalCompleted(logger, ended, goal.Id);
            }

            return (goal, true);
        });
}