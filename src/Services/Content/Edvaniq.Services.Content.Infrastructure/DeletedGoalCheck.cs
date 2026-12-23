using Edvaniq.Services.Content.Application;

using Microsoft.EntityFrameworkCore;

namespace Edvaniq.Services.Content.Infrastructure;

internal static class DeletedGoalCheck
{
    // Right before the save, an upload may have started before the deletion
    public static async Task RefuseDeletedGoalAsync(this ContentDbContext db, Guid? learningGoalId, CancellationToken cancellationToken)
    {
        if (await db.DeletedLearningGoals.AnyAsync(goal => goal.LearningGoalId == learningGoalId, cancellationToken))
        {
            throw new LearningGoalDeletedException();
        }
    }
}