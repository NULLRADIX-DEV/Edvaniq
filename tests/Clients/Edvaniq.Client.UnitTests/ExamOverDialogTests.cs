using Bunit;

using Edvaniq.Client.Core;
using Edvaniq.Client.UI.Feedback;
using Edvaniq.Client.UI.Pages;
using Edvaniq.Client.UI.Shell;

using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Client.UnitTests;

// #521: Home asks once per goal what comes after its exam
public sealed class ExamOverDialogTests : BunitContext
{
    private static readonly LearningGoalInfo Bio = new(
        Guid.NewGuid(), LearningGoalValues.ExamPreparation, "Biologie", "Klausur", new DateOnly(2026, 12, 1), "UpperSecondary", "en", "eine 2",
        DateTime.UnixEpoch, InPlan: true, UpdatedAt: new DateTime(2026, 11, 30, 8, 15, 30, DateTimeKind.Utc), Status: LearningGoalValues.NeedsDecision);

    private static readonly LearningGoalInfo Math = Bio with { Id = Guid.NewGuid(), Name = "Mathe" };

    private static readonly LearningGoalInfo Running = Bio with { Id = Guid.NewGuid(), Name = "Chemie", Status = LearningGoalValues.Active };

    private readonly FakeLearningGoals goals = new();
    private readonly FakeReturnSignal signal = new();
    private readonly Drafts drafts = new();
    private readonly BunitJSModuleInterop module;
    private readonly JSRuntimeInvocationHandler<bool> opening;
    private int decided;

    public ExamOverDialogTests()
    {
        Services.AddSingleton<ILearningGoals>(goals);
        Services.AddSingleton<IReturnSignal>(signal);
        Services.AddSingleton(drafts);
        drafts.Claim("lernfuchs");
        JSInterop.Mode = JSRuntimeMode.Loose;
        module = JSInterop.SetupModule(ExamOverDialog.Module);
        module.SetupVoid("close", _ => true).SetVoidResult();
        opening = module.Setup<bool>("open", _ => true);
        opening.SetResult(true);
    }

    [Fact]
    public void OnlyGoalsWithTheirExamOver_AreAskedAbout()
    {
        goals.List(Running, Bio with { Status = LearningGoalValues.Completed });

        var view = RenderDialog();

        Assert.Empty(view.FindAll("dialog h2"));
        Assert.Empty(module.Invocations["open"]);
    }

    // AC1: one question per goal, and none of them again on the next visit
    [Fact]
    public void EveryGoal_IsAskedAboutOnce()
    {
        goals.List(Running, Bio, Math);

        var view = RenderDialog();
        Assert.Equal("Geschafft: Der Termin für „Biologie“ ist vorbei.", Heading(view));
        view.Find(".exam-over-later").Click();
        Assert.Equal("Geschafft: Der Termin für „Mathe“ ist vorbei.", Heading(view));
        view.Find(".exam-over-later").Click();

        AssertClosed(view);
        signal.Return();
        AssertClosed(view);
        AssertClosed(RenderDialog());
        Assert.Single(module.Invocations["open"]);
    }

    // AC1: another account on the same device gets its own questions
    [Fact]
    public void AnotherLogin_IsAskedAgain()
    {
        goals.List(Bio);
        RenderDialog().Find(".exam-over-later").Click();

        drafts.Claim("jemand anders");

        Assert.NotEmpty(RenderDialog().FindAll("dialog h2"));
    }

    // AC2: deciding later, by button or Escape, sends nothing
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Later_LeavesTheGoalAsItIs(bool escape)
    {
        goals.List(Bio);
        var view = RenderDialog();

        if (escape)
        {
            view.Find("dialog").TriggerEvent("onclose", EventArgs.Empty);
        }
        else
        {
            view.Find(".exam-over-later").Click();
        }

        AssertClosed(view);
        Assert.Empty(goals.Completed);
        Assert.Empty(goals.Changed);
        Assert.Equal(0, decided);
    }

    [Fact]
    public void Escape_GoesOnWithTheNextGoal()
    {
        goals.List(Bio, Math);
        var view = RenderDialog();

        view.Find("dialog").TriggerEvent("onclose", EventArgs.Empty);

        Assert.Contains("Mathe", Heading(view), StringComparison.Ordinal);
        Assert.Equal(2, module.Invocations["open"].Count);
    }

    // AC2: ends the goal, the plan follows
    [Fact]
    public void Complete_EndsTheGoal()
    {
        var done = Bio with { Status = LearningGoalValues.Completed };
        goals.List(Bio).List(done);
        goals.Completions.Enqueue(CallOutcome<LearningGoalInfo>.Ok(done));
        var view = RenderDialog();

        view.Find(".exam-over-complete").Click();

        AssertClosed(view);
        Assert.Equal([Bio.Id], goals.Completed);
        Assert.Equal((2, 1), (goals.ListCalls, decided));
    }

    // Extended elsewhere at the same moment: whatever the answer says, the list knows better
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Complete_WhileExtendedElsewhere_SaysItGoesOn(bool answeredCompleted)
    {
        goals.List(Bio).List(Bio with { ExamDate = new DateOnly(2027, 3, 1), Status = LearningGoalValues.Active });
        goals.Completions.Enqueue(answeredCompleted
            ? CallOutcome<LearningGoalInfo>.Ok(Bio with { Status = LearningGoalValues.Completed })
            : new(CallResult.Conflict));
        var view = RenderDialog();

        view.Find(".exam-over-complete").Click();

        Assert.Equal(FeedbackTexts.ExamOver.Extended, Status(view));
        view.Find(".exam-over-go-on").Click();
        AssertClosed(view);
        Assert.Equal(1, decided);
    }

    // AC2: only the date changes, everything else goes back as it was read
    [Fact]
    public void NewDate_KeepsEverythingElse()
    {
        goals.List(Bio);
        goals.Changes.Enqueue(CallOutcome<LearningGoalInfo>.Ok(Bio with { ExamDate = new DateOnly(2027, 3, 1), Status = LearningGoalValues.Active }));
        var view = RenderDialog();

        Extend(view, "2027-03-01");

        AssertClosed(view);
        var (id, sent) = Assert.Single(goals.Changed);
        Assert.Equal(Bio.Id, id);
        Assert.Equal(new EditedLearningGoal("Biologie", "Klausur", "2027-03-01", "UpperSecondary", "en", "eine 2", Bio.ChangedAt), sent);
        Assert.Equal(1, decided);
    }

    // Changed elsewhere meanwhile: the second try carries the new values, not the ones from before
    [Theory]
    [InlineData(LearningGoalValues.NeedsDecision)]
    [InlineData(LearningGoalValues.Completed)]
    public void NewDate_AfterAChangeElsewhere_LosesNothing(string status)
    {
        var newer = Bio with { Name = "Bio LK", Goal = "eine 1", Level = "University", UpdatedAt = Bio.UpdatedAt!.Value.AddHours(1), Status = status };
        goals.List(Bio).List(newer);
        goals.Changes.Enqueue(new(CallResult.Conflict));
        goals.Changes.Enqueue(CallOutcome<LearningGoalInfo>.Ok(newer));
        var view = RenderDialog();

        Extend(view, "2027-03-01");

        Assert.Contains(FeedbackTexts.GoalEdit.Changed, Status(view), StringComparison.Ordinal);
        Assert.Contains(FeedbackTexts.ExamOver.ChangedHint, Status(view), StringComparison.Ordinal);
        Assert.Equal("2027-03-01", view.Find("#exam-over-date").GetAttribute("value"));
        view.Find("form").Submit();

        AssertClosed(view);
        Assert.Equal(new EditedLearningGoal("Bio LK", "Klausur", "2027-03-01", "University", "en", "eine 1", newer.ChangedAt), goals.Changed[1].Goal);
    }

    [Fact]
    public void NewDate_WhileExtendedElsewhere_KeepsTheOtherDate()
    {
        goals.List(Bio).List(Bio with { ExamDate = new DateOnly(2027, 5, 1), Status = LearningGoalValues.Active });
        goals.Changes.Enqueue(new(CallResult.Conflict));
        var view = RenderDialog();

        Extend(view, "2027-03-01");

        Assert.Equal(FeedbackTexts.ExamOver.Extended, Status(view));
        Assert.Single(goals.Changed);
    }

    [Theory]
    [InlineData("", FeedbackTexts.ExamOver.DateMissing)]
    [InlineData("2026-12-01", FeedbackTexts.ExamOver.DatePast)]
    public void NewDate_ThatCantBeRight_IsNotSent(string date, string error)
    {
        goals.List(Bio);
        var view = RenderDialog();

        Extend(view, date);

        Assert.EndsWith(error, view.Find("#exam-over-date-error").TextContent, StringComparison.Ordinal);
        Assert.Empty(goals.Changed);
    }

    // Planning knows the study day, its word stands at the field
    [Fact]
    public void NewDate_RejectedByPlanning_SaysSoAtTheField()
    {
        goals.List(Bio);
        goals.Changes.Enqueue(new(CallResult.Rejected, FieldErrors: new Dictionary<string, string> { [LearningGoalValues.Fields.ExamDate] = "Zu früh." }));
        var view = RenderDialog();

        Extend(view, "2026-12-02");

        Assert.EndsWith("Zu früh.", view.Find("#exam-over-date-error").TextContent, StringComparison.Ordinal);
        Assert.Equal(0, decided);
    }

    [Fact]
    public void Back_ReturnsToTheChoice()
    {
        goals.List(Bio);
        var view = RenderDialog();
        view.Find(".exam-over-new-date").Click();

        view.Find(".exam-over-back").Click();

        Assert.NotEmpty(view.FindAll(".exam-over-complete"));
        Assert.Empty(view.FindAll("#exam-over-date"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AGoalDeletedMeanwhile_IsSkipped(bool complete)
    {
        goals.List(Bio, Math);
        goals.Completions.Enqueue(new(CallResult.NotFound));
        goals.Changes.Enqueue(new(CallResult.NotFound));
        var view = RenderDialog();

        if (complete)
        {
            view.Find(".exam-over-complete").Click();
        }
        else
        {
            Extend(view, "2027-03-01");
        }

        Assert.Contains("Mathe", Heading(view), StringComparison.Ordinal);
        Assert.Equal("", Status(view));
    }

    // #522: with the last goal deleted nobody asks what comes after its exam
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ADeletedGoal_IsNotAskedAbout(bool deferred)
    {
        goals.List(Bio);
        if (deferred)
        {
            RenderDialog().Find(".exam-over-later").Click();
        }

        await goals.DeleteAsync(Bio.Id, cancellationToken: Xunit.TestContext.Current.CancellationToken);
        drafts.Claim("jemand anders");
        var opened = module.Invocations["open"].Count;

        var view = RenderDialog();

        AssertClosed(view);
        Assert.Equal(opened, module.Invocations["open"].Count);
    }

    // Stays open with the entry, and says a limit in its own words
    [Theory]
    [InlineData(CallResult.Failed, FeedbackTexts.Connection.Advice)]
    [InlineData(CallResult.Limited, CallProblem.TooMany)]
    public void AFailure_KeepsTheDialogAndTheDate(CallResult result, string words)
    {
        goals.List(Bio);
        goals.Changes.Enqueue(new(result));
        var view = RenderDialog();

        Extend(view, "2027-03-01");

        Assert.Contains(FeedbackTexts.ExamOver.Failed, Status(view), StringComparison.Ordinal);
        Assert.Contains(words, Status(view), StringComparison.Ordinal);
        Assert.Equal("2027-03-01", view.Find("#exam-over-date").GetAttribute("value"));
        Assert.Equal(0, decided);
    }

    // The way to the login must not lie under the dialog
    [Fact]
    public void LoginRanOut_MakesRoom_AndAsksAgainLater()
    {
        goals.List(Bio);
        goals.Completions.Enqueue(CallOutcome<LearningGoalInfo>.SignedOut);
        var view = RenderDialog();

        view.Find(".exam-over-complete").Click();

        AssertClosed(view);
        Assert.NotEmpty(RenderDialog().FindAll("dialog h2"));
    }

    // Typing somewhere or in the open menu: no question now, the next return asks
    [Fact]
    public void ABusyUser_IsAskedLater()
    {
        goals.List(Bio);
        opening.SetResult(false);
        var view = RenderDialog();
        AssertClosed(view);

        opening.SetResult(true);
        signal.Return();

        Assert.Contains("Biologie", Heading(view), StringComparison.Ordinal);
    }

    [Fact]
    public void ListNotLoaded_StaysQuiet()
    {
        goals.List(CallOutcome<IReadOnlyList<LearningGoalInfo>>.Failed());

        var view = RenderDialog();

        AssertClosed(view);
        Assert.Empty(view.FindAll(".connection-problem"));
    }

    // Escape while it saves: the answer still finds its dialog, a second click sends nothing
    [Fact]
    public void WhileSaving_TheDialogStays_AndSendsOnce()
    {
        var hold = new TaskCompletionSource();
        goals.List(Bio);
        goals.HoldChange = hold;
        var view = RenderDialog();
        view.Find(".exam-over-complete").Click();
        Assert.Equal(FeedbackTexts.ExamOver.Saving, Status(view));

        view.Find(".exam-over-complete").Click();
        view.Find(".exam-over-later").Click();
        view.Find("dialog").TriggerEvent("onclose", EventArgs.Empty);

        Assert.Equal(2, module.Invocations["open"].Count);
        hold.SetResult();
        view.WaitForAssertion(() => Assert.Contains(FeedbackTexts.ExamOver.Failed, Status(view), StringComparison.Ordinal));
        Assert.Single(goals.Completed);
    }

    private IRenderedComponent<ExamOverDialog> RenderDialog() =>
        Render<ExamOverDialog>(parameters => parameters.Add(p => p.OnDecided, () => decided++));

    private static void Extend(IRenderedComponent<ExamOverDialog> view, string date)
    {
        view.Find(".exam-over-new-date").Click();
        view.Find("#exam-over-date").Change(date);
        view.Find("form").Submit();
    }

    private static string Heading(IRenderedComponent<ExamOverDialog> view) => view.Find("dialog h2").TextContent.Trim();

    private static string Status(IRenderedComponent<ExamOverDialog> view) => view.Find(".exam-over-status").TextContent.Trim();

    private static void AssertClosed(IRenderedComponent<ExamOverDialog> view) => Assert.Empty(view.FindAll("dialog h2"));
}