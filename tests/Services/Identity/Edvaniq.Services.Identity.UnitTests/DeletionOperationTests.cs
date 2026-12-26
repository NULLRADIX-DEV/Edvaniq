using Edvaniq.Services.Identity.Domain;

namespace Edvaniq.Services.Identity.UnitTests;

public sealed class DeletionOperationTests
{
    private static readonly DateTime Start = new(2026, 12, 23, 10, 0, 0, DateTimeKind.Utc);

    private readonly DeletionOperation operation = DeletionOperation.Start("user", "hash", Start, DeletionTrigger.User, ["planning", "content"]);

    [Fact]
    public void LastConfirmation_CompletesIt_AndDropsTheUser()
    {
        operation.Confirm("planning", Start.AddMinutes(3));
        Assert.Equal((null, "user"), (operation.CompletedAt, operation.UserId));

        operation.Confirm("content", Start.AddMinutes(5));

        Assert.Equal((Start.AddMinutes(5), null, "hash"), (operation.CompletedAt, operation.UserId, operation.UserHash));
    }

    [Fact]
    public void SecondConfirmation_ChangesNothing()
    {
        operation.Confirm("planning", Start.AddMinutes(3));
        operation.Confirm("planning", Start.AddMinutes(9));

        Assert.Equal(Start.AddMinutes(3), operation.Confirmations.Single(item => item.Service == "planning").ConfirmedAt);
        Assert.Null(operation.CompletedAt);
    }

    [Fact]
    public void ConfirmationOfAnUnknownService_DoesNotCount()
    {
        operation.Confirm("planning", Start);
        operation.Confirm("tutor", Start);

        Assert.Null(operation.CompletedAt);
    }

    [Fact]
    public void Repeats_ComeAfterOneHour_ThenEverySix()
    {
        var due = Enumerable.Range(0, 24 * 60).Where(minute => operation.RepeatIfDue(Start.AddMinutes(minute))).ToList();

        Assert.Equal([60, 7 * 60, 13 * 60, 19 * 60], due);
        Assert.Equal(4, operation.Repeats);
    }

    [Fact]
    public void Overdue_OnlyAfterADay_AndOnlyWhileOpen()
    {
        Assert.False(operation.IsOverdue(Start.AddHours(24).AddSeconds(-1)));
        Assert.True(operation.IsOverdue(Start.AddHours(24)));

        operation.Confirm("planning", Start);
        operation.Confirm("content", Start);

        Assert.False(operation.IsOverdue(Start.AddHours(24)));
        Assert.False(operation.RepeatIfDue(Start.AddHours(24)));
    }
}