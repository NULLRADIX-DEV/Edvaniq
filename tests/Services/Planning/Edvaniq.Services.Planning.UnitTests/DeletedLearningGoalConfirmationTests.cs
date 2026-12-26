using Edvaniq.Services.Planning.Domain;

namespace Edvaniq.Services.Planning.UnitTests;

public sealed class DeletedLearningGoalConfirmationTests
{
    private static readonly DateTime Start = new(2026, 12, 23, 10, 0, 0, DateTimeKind.Utc);

    private readonly DeletedLearningGoal goal = DeletedLearningGoal.Of("alice", Guid.NewGuid(), Start);

    [Theory]
    [InlineData(GoalDataService.Content, GoalDataService.Knowledge)]
    [InlineData(GoalDataService.Knowledge, GoalDataService.Content)]
    public void Confirmation_CountsForItsServiceOnly_AndTheFirstStays(GoalDataService service, GoalDataService other)
    {
        goal.Confirm(service, Start.AddMinutes(3));
        goal.Confirm(service, Start.AddMinutes(9));

        Assert.Equal((Start.AddMinutes(3), null), (goal.ConfirmedAt(service), goal.ConfirmedAt(other)));
    }

    [Fact]
    public void UnknownService_IsRefused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => goal.Confirm((GoalDataService)7, Start));
        Assert.Throws<ArgumentOutOfRangeException>(() => goal.ConfirmedAt((GoalDataService)7));
    }
}