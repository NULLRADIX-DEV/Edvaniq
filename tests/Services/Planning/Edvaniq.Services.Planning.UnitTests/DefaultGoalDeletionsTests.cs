using Edvaniq.Services.Planning.Domain;

namespace Edvaniq.Services.Planning.UnitTests;

public sealed class DefaultGoalDeletionsTests
{
    private const string Owner = "alice";

    [Fact]
    public void DefaultId_IsANewOne_AfterEachDeletion()
    {
        Guid[] ids = [.. Enumerable.Range(0, 4).Select(deletions => LearningGoal.DefaultIdFor(Owner, deletions))];

        Assert.Equal(4, ids.Distinct().Count());
        Assert.Equal(LearningGoal.DefaultIdFor(Owner), ids[0]);
        Assert.Equal(ids[2], LearningGoal.CreateDefault(Owner, DateTime.UtcNow, deletions: 2).Id);
        Assert.NotEqual(ids[1], LearningGoal.DefaultIdFor("bob", 1));
    }

    [Fact]
    public void DeletedDefaultGoal_MovesOn_OnlyOnce()
    {
        var deletions = DefaultGoalDeletions.None(Owner);
        HashSet<Guid> deleted = [LearningGoal.DefaultIdFor(Owner)];

        Assert.True(deletions.MovePast(deleted));
        Assert.False(deletions.MovePast(deleted));
        Assert.Equal(1, deletions.Count);
    }

    [Fact]
    public void AnotherDeletedGoal_KeepsTheDefaultId()
    {
        var deletions = DefaultGoalDeletions.None(Owner);

        Assert.False(deletions.MovePast(new HashSet<Guid> { Guid.NewGuid(), LearningGoal.DefaultIdFor("bob"), LearningGoal.DefaultIdFor(Owner, 1) }));
        Assert.Equal(0, deletions.Count);
    }

    // #546: a restored database starts from an old count
    [Fact]
    public void SeveralDeletedDefaultGoals_AreAllPassed()
    {
        var deletions = DefaultGoalDeletions.None(Owner);

        Assert.True(deletions.MovePast(Enumerable.Range(0, 3).Select(count => LearningGoal.DefaultIdFor(Owner, count)).ToHashSet()));
        Assert.Equal(3, deletions.Count);
    }
}