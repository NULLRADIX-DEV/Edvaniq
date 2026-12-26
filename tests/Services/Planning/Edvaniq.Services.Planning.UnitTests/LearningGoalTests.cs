using Edvaniq.Services.Planning.Domain;

namespace Edvaniq.Services.Planning.UnitTests;

public sealed class LearningGoalTests
{
    // The key that keeps it to one default goal per user: the same user always gets the same id.
    [Fact]
    public void DefaultId_IsTheSameForTheSameUser()
    {
        Assert.Equal(LearningGoal.DefaultIdFor("alice"), LearningGoal.DefaultIdFor("alice"));
        Assert.Equal(LearningGoal.DefaultIdFor("alice"), LearningGoal.CreateDefault("alice", DateTime.UtcNow).Id);
    }

    // User ids are compared byte for byte, so "Alice" is someone else.
    [Fact]
    public void DefaultId_DiffersPerUser()
    {
        Assert.NotEqual(LearningGoal.DefaultIdFor("alice"), LearningGoal.DefaultIdFor("bob"));
        Assert.NotEqual(LearningGoal.DefaultIdFor("alice"), LearningGoal.DefaultIdFor("Alice"));
    }

    // Pinned, a stored default goal must keep its id across releases.
    [Fact]
    public void DefaultId_DoesNotChange()
    {
        var id = LearningGoal.DefaultIdFor("alice");

        Assert.Equal(8, id.Version);
        Assert.Equal(DefaultIdOfAlice, id);
    }

    [Fact]
    public void DefaultId_NeedsAUser() =>
        Assert.ThrowsAny<ArgumentException>(() => LearningGoal.DefaultIdFor(""));

    private static readonly DateTime Created = new(2026, 11, 1, 8, 0, 0, DateTimeKind.Utc);

    // #516: everything but the kind changes, and the goal says when.
    [Fact]
    public void Update_ChangesTheFields_KeepsKindAndCreatedAt()
    {
        var goal = LearningGoal.Create(Guid.NewGuid(), "alice", Exam("Mathe", new DateOnly(2026, 12, 1)), Created);
        var at = new DateTime(2026, 11, 12, 9, 30, 0, DateTimeKind.Utc).AddTicks(7);

        goal.Update(
            new LearningGoalFields(LearningGoalKind.ExamPreparation, "Mathe neu", ExamType.Klausur, new DateOnly(2026, 12, 15), LearningLevel.UpperSecondary, "en", "eine 1"),
            at);

        Assert.Equal(
            (LearningGoalKind.ExamPreparation, "Mathe neu", ExamType.Klausur, new DateOnly(2026, 12, 15), LearningLevel.UpperSecondary, "en", "eine 1"),
            (goal.Kind, goal.Name, goal.ExamType, goal.ExamDate, goal.Level, goal.OutputLanguage, goal.Goal));
        Assert.Equal(Created, goal.CreatedAt);
        Assert.Equal(at.AddTicks(-7), goal.UpdatedAt);
        Assert.Equal(goal.UpdatedAt, goal.ChangedAt);
    }

    [Fact]
    public void UpdatedAt_IsNullUntilTheFirstChange()
    {
        var goal = LearningGoal.Create(Guid.NewGuid(), "alice", Exam("Mathe", null), Created);

        Assert.Null(goal.UpdatedAt);
        Assert.Equal(Created, goal.ChangedAt);
    }

    [Fact]
    public void Update_WithAnotherKind_Throws()
    {
        var goal = LearningGoal.Create(Guid.NewGuid(), "alice", Exam("Mathe", null), Created);

        Assert.Throws<ArgumentException>(() =>
            goal.Update(new LearningGoalFields(LearningGoalKind.FreeLearning, "Mathe", null, null, null, "de", null), Created));
        Assert.Equal(LearningGoalKind.ExamPreparation, goal.Kind);
        Assert.Null(goal.UpdatedAt);
    }

    [Fact]
    public void Update_OfADefaultGoalNobodyTookOver_Throws() =>
        Assert.Throws<InvalidOperationException>(() =>
            LearningGoal.CreateDefault("alice", Created).Update(Exam("Mathe", null), Created));

    // #520: the exam day still belongs to the exam, it ends at four in the morning
    [Theory]
    [InlineData("2026-11-30T10:00:00Z", LearningGoalStatus.Active)]
    [InlineData("2026-12-01T10:00:00Z", LearningGoalStatus.Active)]
    [InlineData("2026-12-02T02:59:00Z", LearningGoalStatus.Active)]
    [InlineData("2026-12-02T03:00:00Z", LearningGoalStatus.NeedsDecision)]
    [InlineData("2027-12-01T10:00:00Z", LearningGoalStatus.NeedsDecision)]
    public void AfterTheExam_AGoalNeedsADecision(string now, LearningGoalStatus status) =>
        Assert.Equal(status, GoalWithExam(ExamDay).StatusAt(Utc(now)));

    [Fact]
    public void WithoutADate_AGoalNeverNeedsADecision_AndCantBeCompleted()
    {
        var goal = GoalWithExam(null);
        var muchLater = Created.AddYears(5);

        Assert.False(goal.Complete(muchLater));
        Assert.Equal(LearningGoalStatus.Active, goal.StatusAt(muchLater));
        Assert.Null(goal.UpdatedAt);
    }

    [Theory]
    [InlineData("2026-12-01T10:00:00Z", false)]
    [InlineData("2026-12-02T02:59:00Z", false)]
    [InlineData("2026-12-02T03:00:00Z", true)]
    public void Complete_WorksOnlyAfterTheExam(string now, bool completed)
    {
        var goal = GoalWithExam(ExamDay);

        Assert.Equal(completed, goal.Complete(Utc(now)));
        Assert.Equal((completed, completed ? Utc(now) : null), (goal.IsCompleted, goal.UpdatedAt));
    }

    [Fact]
    public void CompletingAgain_ChangesNothing()
    {
        var goal = GoalWithExam(ExamDay);
        goal.Complete(DayAfter);

        Assert.True(goal.Complete(DayAfter.AddHours(1)));
        Assert.Equal((LearningGoalStatus.Completed, DayAfter), (goal.StatusAt(DayAfter), goal.UpdatedAt));
    }

    [Fact]
    public void ACompletedGoal_StaysCompleted_WhenOnlyItsNameChanges()
    {
        var goal = GoalWithExam(ExamDay);
        goal.Complete(DayAfter);

        goal.Update(Exam("Mathe 2", ExamDay), DayAfter.AddHours(1));

        Assert.Equal(LearningGoalStatus.Completed, goal.StatusAt(DayAfter.AddDays(30)));
    }

    [Fact]
    public void ANewDate_OpensTheGoal_AndOnceItPassesTheUserDecidesAgain()
    {
        var goal = GoalWithExam(ExamDay);
        goal.Complete(DayAfter);

        goal.Update(Exam("Mathe", ExamDay.AddDays(20)), DayAfter);

        Assert.Equal(LearningGoalStatus.Active, goal.StatusAt(DayAfter));
        Assert.Equal(LearningGoalStatus.NeedsDecision, goal.StatusAt(DayAfter.AddDays(20)));
        Assert.True(goal.Complete(DayAfter.AddDays(20)));
    }

    [Fact]
    public void WithoutItsDate_ACompletedGoalIsOpenAgain()
    {
        var goal = GoalWithExam(ExamDay);
        goal.Complete(DayAfter);

        goal.Update(Exam("Mathe", null), DayAfter);

        Assert.Equal((LearningGoalStatus.Active, false), (goal.StatusAt(DayAfter), goal.IsCompleted));
    }

    private static readonly DateOnly ExamDay = new(2026, 12, 1);

    private static readonly DateTime DayAfter = new(2026, 12, 2, 9, 0, 0, DateTimeKind.Utc);

    private static LearningGoal GoalWithExam(DateOnly? date) => LearningGoal.Create(Guid.NewGuid(), "alice", Exam("Mathe", date), Created);

    private static DateTime Utc(string time) =>
        DateTime.Parse(time, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AdjustToUniversal);

    private static LearningGoalFields Exam(string name, DateOnly? date) =>
        new(LearningGoalKind.ExamPreparation, name, ExamType.Schulaufgabe, date, null, "de", null);

    private static readonly Guid DefaultIdOfAlice = Guid.Parse("33c7c1a5-662f-8515-8df2-0e5e9cfffe86");
}