using Edvaniq.BuildingBlocks.Domain;

namespace Edvaniq.Services.Planning.Domain;

// How often the user deleted the goal with the default id, no row means never
public sealed class DefaultGoalDeletions : IOwnedByUser
{
    private DefaultGoalDeletions(string ownerId) => OwnerId = ownerId;

    public string OwnerId { get; private set; }

    public int Count { get; private set; }

    public static DefaultGoalDeletions None(string ownerId) => new(ownerId);

    // Several steps at once after a restore, whatever order the deletions are repeated in.
    public bool MovePast(IReadOnlySet<Guid> deletedGoals)
    {
        ArgumentNullException.ThrowIfNull(deletedGoals);
        var before = Count;
        while (deletedGoals.Contains(LearningGoal.DefaultIdFor(OwnerId, Count)))
        {
            Count++;
        }

        return Count != before;
    }
}