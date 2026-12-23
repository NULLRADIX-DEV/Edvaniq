using Edvaniq.BuildingBlocks.Infrastructure;
using Edvaniq.Services.Planning.Application;
using Edvaniq.Services.Planning.Domain;

using Microsoft.EntityFrameworkCore;

namespace Edvaniq.Services.Planning.Infrastructure;

internal sealed class DeletedLearningGoals(PlanningDbContext db, TimeProvider time) : IDeletedLearningGoals
{
    // Past the owner filter on purpose, the callers are services
    public async Task<IReadOnlyList<DeletedLearningGoal>> SinceAsync(DateTime since, GoalDataService service, CancellationToken cancellationToken)
    {
        var all = db.DeletedLearningGoals.IgnoreQueryFilters([ServiceDbContext.OwnerFilter]).AsNoTracking();
        var (open, confirmed) = service switch
        {
            GoalDataService.Content => (all.Where(goal => goal.ContentConfirmedAt == null), all.Where(goal => goal.ContentConfirmedAt != null)),
            GoalDataService.Knowledge => (all.Where(goal => goal.KnowledgeConfirmedAt == null), all.Where(goal => goal.KnowledgeConfirmedAt != null)),
            _ => throw new ArgumentOutOfRangeException(nameof(service), service, null),
        };

        var goals = await OldestAsync(open, IDeletedLearningGoals.MaxListed, cancellationToken);
        if (goals.Count < IDeletedLearningGoals.MaxListed)
        {
            goals.AddRange(await OldestAsync(confirmed.Where(goal => goal.DeletedAt >= since), IDeletedLearningGoals.MaxListed - goals.Count, cancellationToken));
        }

        return goals;
    }

    // The id alone, no address may name the user
    public async Task<bool> ConfirmAsync(Guid learningGoalId, GoalDataService service, CancellationToken cancellationToken)
    {
        var goals = await db.DeletedLearningGoals.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .Where(goal => goal.LearningGoalId == learningGoalId)
            .ToListAsync(cancellationToken);
        foreach (var goal in goals)
        {
            goal.Confirm(service, time.GetUtcNow().UtcDateTime);
        }

        await db.SaveChangesAsync(cancellationToken);
        return goals.Count > 0;
    }

    public IReadOnlyList<DeletedLearningGoal> List() =>
        [.. db.DeletedLearningGoals.IgnoreQueryFilters([ServiceDbContext.OwnerFilter]).AsNoTracking()
            .OrderBy(goal => goal.DeletedAt)
            .ThenBy(goal => goal.LearningGoalId)];

    public async Task<bool> IsDeletedAsync(string ownerId, Guid learningGoalId, CancellationToken cancellationToken) =>
        await db.DeletedLearningGoals.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .AnyAsync(goal => goal.OwnerId == ownerId && goal.LearningGoalId == learningGoalId, cancellationToken)
        || await db.OwnerlessGoalDeletions.AnyAsync(goal => goal.LearningGoalId == learningGoalId, cancellationToken);

    private static Task<List<DeletedLearningGoal>> OldestAsync(IQueryable<DeletedLearningGoal> goals, int count, CancellationToken cancellationToken) =>
        goals.OrderBy(goal => goal.DeletedAt).ThenBy(goal => goal.LearningGoalId).Take(count).ToListAsync(cancellationToken);
}