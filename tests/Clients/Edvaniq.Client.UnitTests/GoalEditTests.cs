using AngleSharp.Dom;

using Bunit;
using Bunit.TestDoubles;

using Edvaniq.Client.Core;
using Edvaniq.Client.UI.Feedback;
using Edvaniq.Client.UI.Pages;
using Edvaniq.Client.UI.Shell;

using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Client.UnitTests;

// #517: no entry gets lost without a question, no older state overwrites a newer one.
public sealed class GoalEditTests : BunitContext
{
    private const string TraceId = "4bf92f3577b34da6a3ce929d0e0e4736";

    private static readonly DateTime CreatedAt = new(2026, 11, 12, 10, 0, 0, DateTimeKind.Utc);

    private static readonly LearningGoalInfo Bio = new(
        Guid.NewGuid(), "ExamPreparation", "Biologie-Klausur", "Klausur", new DateOnly(2027, 3, 1), "UpperSecondary", "de", "eine 2",
        CreatedAt, InPlan: true);

    private static readonly LearningGoalInfo Csharp = new(
        Guid.NewGuid(), "FreeLearning", "C# lernen", null, null, null, "en", null, CreatedAt);

    private readonly FakeLearningGoals goals = new();
    private readonly Drafts drafts = new();
    private readonly SessionWatch watch = new();
    private readonly BunitAuthorizationContext authorization;

    public GoalEditTests()
    {
        drafts.Claim("ben");
        Services.AddSingleton<ILearningGoals>(goals);
        Services.AddSingleton(drafts);
        Services.AddSingleton(watch);
        authorization = AddAuthorization();
        authorization.SetAuthorized("ben");
        JSInterop.Mode = JSRuntimeMode.Loose;
        SetRendererInfo(new RendererInfo("WebAssembly", isInteractive: true));
    }

    private BunitNavigationManager Navigation => Services.GetRequiredService<BunitNavigationManager>();

    [Theory]
    [InlineData("de-DE")]
    [InlineData("ja-JP")]
    [InlineData("")]
    public void Exam_FillsEveryField(string culture)
    {
        using var _ = Cultures.Use(culture);
        var page = Open(Bio);

        Assert.Equal(FeedbackTexts.Goal.ExamPreparation, page.Find(".goal-edit-kind").TextContent);
        Assert.Equal("Biologie-Klausur", Value(page, "#goal-name"));
        Assert.Equal("Klausur", Value(page, "#goal-exam-type"));
        Assert.Equal("2027-03-01", Value(page, "#goal-exam-date"));
        Assert.Equal("eine 2", Value(page, "#goal-goal"));
        Assert.Equal("UpperSecondary", Value(page, "#goal-level"));
        Assert.True(page.Find("#goal-language-de").HasAttribute("checked"));
        Assert.Equal(FeedbackTexts.GoalEdit.LevelNote, page.Find("#goal-level-note").TextContent);
        Assert.Equal($"themen/verzeichnis?lernziel={Bio.Id}", page.Find(".goal-edit-topics a").GetAttribute("href"));
    }

    [Fact]
    public void FreeLearning_HasNoExamFields()
    {
        var page = Open(Csharp);

        Assert.Equal(FeedbackTexts.Goal.FreeLearning, page.Find(".goal-edit-kind").TextContent);
        Assert.Empty(page.FindAll("#goal-exam-type, #goal-exam-date"));
        Assert.True(page.Find("#goal-language-en").HasAttribute("checked"));
    }

    // AC1 and AC2: every field goes to Planning, and the plan is one link away.
    [Fact]
    public void Save_SendsTheFields_AndLeadsToThePlan()
    {
        var page = Open(Bio);
        page.Find("#goal-name").Input("  Bio 2 ");
        page.Find("#goal-exam-type").Change("Schulaufgabe");
        page.Find("#goal-exam-date").Change("2027-04-15");
        page.Find("#goal-goal").Input(" ");
        page.Find("#goal-level").Change("University");
        page.Find("#goal-language-en").Change("en");
        goals.Changes.Enqueue(Stored(Bio with { Name = "Bio 2" }, CreatedAt.AddDays(1)));

        Save(page);

        Assert.Equal(
            (Bio.Id, new EditedLearningGoal("Bio 2", "Schulaufgabe", "2027-04-15", "University", "en", null, CreatedAt)),
            Assert.Single(goals.Changed));
        var said = page.Find("[role=status] .goal-saved").TextContent;
        Assert.Contains(FeedbackTexts.GoalEdit.Saved, said);
        Assert.Contains(FeedbackTexts.GoalEdit.SavedHint, said);
        Assert.Equal(
            [("./", FeedbackTexts.GoalEdit.ToPlan), ("lernziele", FeedbackTexts.GoalEdit.ToGoals)],
            page.FindAll(".state-actions a").Select(link => (link.GetAttribute("href"), link.TextContent)));
    }

    // The second save goes by the answer to the first, not by the state once loaded.
    [Fact]
    public void SavingTwice_StartsFromTheAnswerBefore()
    {
        var page = Open(Csharp);
        goals.Changes.Enqueue(Stored(Csharp with { Name = "C# 1" }, CreatedAt.AddDays(1)));
        goals.Changes.Enqueue(Stored(Csharp with { Name = "C# 2" }, CreatedAt.AddDays(2)));

        page.Find("#goal-name").Input("C# 1");
        Save(page);
        page.Find("#goal-name").Input("C# 2");
        Assert.Empty(page.FindAll(".goal-saved"));
        Save(page);

        Assert.Equal([CreatedAt, CreatedAt.AddDays(1)], goals.Changed.Select(sent => sent.Goal.BasedOn));
        Assert.NotNull(page.Find(".goal-saved"));
    }

    // AC1: what is missing is said at its field, and the first one gets the focus.
    [Fact]
    public void MissingFields_AreSaidAtTheField()
    {
        var page = Open(Bio);
        var nameField = ReferenceId(page.Find("#goal-name"));
        page.Find("#goal-name").Input(" ");
        page.Find("#goal-exam-type").Change("");
        page.Find("#goal-goal").Input(new string('a', LearningGoalValues.GoalMaxLength + 1));

        Save(page);

        Assert.Empty(goals.Changed);
        Assert.Contains(FeedbackTexts.Goal.NameMissing, page.Find("#goal-name-error").TextContent);
        Assert.Contains(FeedbackTexts.Goal.ExamTypeMissing, page.Find("#goal-exam-type-error").TextContent);
        Assert.Contains(FeedbackTexts.Goal.GoalTooLong, page.Find("#goal-goal-error").TextContent);
        AssertFocused(nameField);
    }

    // Planning knows today's date, its message stands at the field.
    [Fact]
    public void ExamDateInThePast_IsSaidAtTheField()
    {
        const string message = "Der Prüfungstermin darf nicht in der Vergangenheit liegen.";
        var page = Open(Bio);
        var dateField = ReferenceId(page.Find("#goal-exam-date"));
        goals.Changes.Enqueue(new(
            CallResult.Rejected, FieldErrors: new Dictionary<string, string> { [LearningGoalValues.Fields.ExamDate] = message }));
        page.Find("#goal-exam-date").Change("2020-01-01");

        Save(page);

        Assert.Contains(message, page.Find("#goal-exam-date-error").TextContent);
        Assert.Equal("2020-01-01", Value(page, "#goal-exam-date"));
        AssertFocused(dateField);
    }

    [Fact]
    public void LevelAndLanguage_AreFoldedUp_UntilTheyHoldAMessage()
    {
        var page = Open(Bio);
        Assert.True(page.Find("#goal-level-panel").HasAttribute("hidden"));
        Assert.Equal(
            $"{FeedbackTexts.Goal.Levels["UpperSecondary"]}, {FeedbackTexts.Goal.OutputLanguages["de"]}",
            page.Find(".goal-edit-now").TextContent);

        var levelField = ReferenceId(page.Find("#goal-level"));
        goals.Changes.Enqueue(new(
            CallResult.Rejected, FieldErrors: new Dictionary<string, string> { [LearningGoalValues.Fields.Level] = "Diese Stufe gibt es nicht." }));
        Save(page);

        Assert.False(page.Find("#goal-level-panel").HasAttribute("hidden"));
        AssertFocused(levelField);
    }

    [Fact]
    public void RejectedWithoutAKnownField_SaysItDidNotWork()
    {
        var page = Open(Csharp);
        goals.Changes.Enqueue(new(
            CallResult.Rejected, FieldErrors: new Dictionary<string, string> { [LearningGoalValues.Fields.Kind] = "?" }));

        Save(page);

        Assert.Contains(FeedbackTexts.Goal.SaveFailed, page.Find("form ~ [role=status]").TextContent);
    }

    [Fact]
    public void SaveFailed_KeepsTheEntries()
    {
        var page = Open(Csharp);
        goals.Changes.Enqueue(CallOutcome<LearningGoalInfo>.Failed(TraceId));
        page.Find("#goal-name").Input("C# 2");

        Save(page);

        var said = page.Find("form ~ [role=status]").TextContent;
        Assert.Contains(FeedbackTexts.Goal.SaveFailed, said);
        Assert.Contains(TraceId, said);
        Assert.Equal("C# 2", Value(page, "#goal-name"));
    }

    [Fact]
    public void ChangedElsewhere_KeepsTheEntries_UntilTheNewStateIsLoaded()
    {
        var page = Open(Csharp);
        goals.Changes.Enqueue(new(CallResult.Conflict));
        page.Find("#goal-name").Input("Mein Name");
        Save(page);

        Assert.Contains(FeedbackTexts.GoalEdit.Changed, page.Find(".goal-changed").TextContent);
        Assert.Contains(FeedbackTexts.GoalEdit.ChangedHint, page.Find(".goal-changed").TextContent);
        Assert.Equal("Mein Name", Value(page, "#goal-name"));

        // Loading fails first, the entries are still there.
        goals.Loads.Clear();
        goals.Loads.Enqueue(CallOutcome<LearningGoalInfo>.Failed(TraceId));
        page.Find(".state-actions button").Click();
        Assert.Contains(FeedbackTexts.GoalEdit.LoadFailed, page.Find("form ~ [role=status]").TextContent);
        Assert.Equal("Mein Name", Value(page, "#goal-name"));

        goals.Loads.Clear();
        goals.Loads.Enqueue(Stored(Csharp with { Name = "Vom Handy" }, CreatedAt.AddDays(3)));
        Assert.Equal(FeedbackTexts.GoalEdit.Reload, page.Find(".state-actions button").TextContent);
        page.Find(".state-actions button").Click();
        Assert.Equal("Vom Handy", Value(page, "#goal-name"));
        Assert.Empty(page.FindAll(".goal-changed"));

        Save(page);
        Assert.Equal(CreatedAt.AddDays(3), goals.Changed[^1].Goal.BasedOn);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void GoalThatIsGone_LeadsToTheGoals(bool onSaving)
    {
        IRenderedComponent<GoalEdit> page;
        if (onSaving)
        {
            page = Open(Csharp);
            goals.Changes.Enqueue(new(CallResult.NotFound));
            page.Find("#goal-name").Input("C# 2");
            Save(page);
        }
        else
        {
            goals.Loads.Enqueue(new(CallResult.NotFound));
            page = RenderPage(Csharp.Id);
        }

        Assert.Contains(FeedbackTexts.GoalEdit.Gone, page.Find("[role=status]").TextContent);
        Assert.Empty(page.FindAll("form"));
        Assert.Equal("lernziele", page.Find(".state-actions a").GetAttribute("href"));
        Navigation.NavigateTo("lernziele");
        Assert.EndsWith("/lernziele", Navigation.Uri, StringComparison.Ordinal);
    }

    [Fact]
    public void LoadFailed_CanBeTriedAgain()
    {
        goals.Loads.Enqueue(CallOutcome<LearningGoalInfo>.Failed(TraceId));
        goals.Loads.Enqueue(CallOutcome<LearningGoalInfo>.Ok(Csharp));
        var page = RenderPage(Csharp.Id);
        Assert.Contains(FeedbackTexts.GoalEdit.LoadFailed, page.Find("[role=status]").TextContent);

        page.Find(".state-actions button").Click();

        Assert.Equal("C# lernen", Value(page, "#goal-name"));
    }

    // AC3: the question holds the page, going on keeps the entries.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LeavingWithChanges_AsksFirst_AndStayingKeepsThem(bool withEscape)
    {
        var page = Open(Csharp);
        var nameField = ReferenceId(page.Find("#goal-name"));
        page.Find("#goal-name").Input("C# 2");
        Assert.True(Lock(page).ConfirmExternalNavigation);

        Navigation.NavigateTo("themen");

        Assert.False(Navigation.Uri.EndsWith("/themen", StringComparison.Ordinal));
        Assert.Equal(FeedbackTexts.GoalEdit.LeaveQuestion, page.Find("#leave-heading").TextContent);
        Assert.Contains(FeedbackTexts.GoalEdit.LeaveHint, page.Find(".leave-question").TextContent);
        Assert.NotEqual(nameField, Assert.IsType<ElementReference>(Assert.Single(Focused).Arguments[0]).Id);

        if (withEscape)
        {
            page.Find(".leave-question").KeyDown("Escape");
        }
        else
        {
            page.Find(".leave-stay").Click();
        }

        Assert.Empty(page.FindAll(".leave-question"));
        Assert.Equal("C# 2", Value(page, "#goal-name"));
        AssertFocused(nameField);
    }

    // #569: the element that had the focus gets it back, the page only helps out
    [Fact]
    public void Staying_GivesTheFocusBack()
    {
        var module = JSInterop.SetupModule(LostFocus.Module);
        var held = module.SetupModule("hold", _ => true);
        held.Setup<bool>("restore").SetResult(true);
        var page = Open(Csharp);
        page.Find("#goal-name").Input("C# 2");
        Navigation.NavigateTo("themen");
        Navigation.NavigateTo("plan");
        var focused = Focused.Count();

        page.Find(".leave-question").KeyDown("Escape");

        Assert.Empty(page.FindAll(".leave-question"));
        Assert.Single(module.Invocations["hold"]);
        Assert.Single(held.Invocations["restore"]);
        Assert.Equal(focused, Focused.Count());
    }

    [Fact]
    public async Task Discarding_GoesWhereTheUserWanted_AndKeepsNoDraft()
    {
        var page = Open(Csharp);
        page.Find("#goal-name").Input("C# 2");
        Navigation.NavigateTo("themen");

        page.Find(".leave-discard").Click();
        Assert.EndsWith("/themen", Navigation.Uri, StringComparison.Ordinal);

        await DisposeComponentsAsync();
        Assert.Equal("C# lernen", Value(RenderPage(Csharp.Id), "#goal-name"));
    }

    // Nothing to lose: untouched, typed back to what it was, or just saved.
    [Theory]
    [InlineData("untouched")]
    [InlineData("typed back")]
    [InlineData("saved")]
    public void LeavingWithoutChanges_AsksNothing(string how)
    {
        var page = Open(Csharp);
        if (how != "untouched")
        {
            page.Find("#goal-name").Input("C# 2");
        }

        if (how == "typed back")
        {
            page.Find("#goal-name").Input("C# lernen ");
        }
        else if (how == "saved")
        {
            goals.Changes.Enqueue(Stored(Csharp with { Name = "C# 2" }, CreatedAt.AddDays(1)));
            Save(page);
        }

        Assert.False(Lock(page).ConfirmExternalNavigation);
        Navigation.NavigateTo("themen");

        Assert.EndsWith("/themen", Navigation.Uri, StringComparison.Ordinal);
        Assert.Empty(page.FindAll(".leave-question"));
    }

    // What was typed while the save was on its way is not saved.
    [Fact]
    public async Task TypedWhileSaving_StaysAndIsAskedAbout()
    {
        var page = Open(Csharp);
        goals.Changes.Enqueue(Stored(Csharp with { Name = "C# 2" }, CreatedAt.AddDays(1)));
        goals.HoldChange = new TaskCompletionSource();
        page.Find("#goal-name").Input("C# 2");
        var saving = page.Find("form").SubmitAsync();
        page.Find("#goal-name").Input("C# 3");
        Save(page);
        goals.HoldChange.SetResult();
        await saving;

        Assert.Single(goals.Changed);
        Assert.Equal("C# 3", Value(page, "#goal-name"));

        // The page may still be finishing the save on another thread, this waits for it
        await page.InvokeAsync(() => Navigation.NavigateTo("themen"));
        Assert.NotNull(page.Find(".leave-question"));
    }

    // No question on the way to the login, the entries come back afterwards.
    [Fact]
    public async Task LoginRanOut_KeepsTheEntries_ForThisGoal()
    {
        var page = Open(Csharp);
        goals.Changes.Enqueue(CallOutcome<LearningGoalInfo>.SignedOut);
        page.Find("#goal-name").Input("C# 2");
        Save(page);
        Assert.Contains(FeedbackTexts.GoalEdit.Kept, page.Find(".goal-kept").TextContent);
        Navigation.NavigateTo("login");
        Assert.EndsWith("/login", Navigation.Uri, StringComparison.Ordinal);
        await DisposeComponentsAsync();

        // Another goal doesn't get them.
        goals.Loads.Clear();
        goals.Loads.Enqueue(CallOutcome<LearningGoalInfo>.Ok(Bio));
        Assert.Equal("Biologie-Klausur", Value(RenderPage(Bio.Id), "#goal-name"));
        await DisposeComponentsAsync();

        // Changed on another device meanwhile, so saving runs into the conflict.
        goals.Loads.Clear();
        goals.Loads.Enqueue(Stored(Csharp with { Name = "Vom Handy" }, CreatedAt.AddDays(1)));
        goals.Changes.Clear();
        goals.Changes.Enqueue(new(CallResult.Conflict));
        var back = RenderPage(Csharp.Id);
        Assert.Equal("C# 2", Value(back, "#goal-name"));
        Assert.Contains(FeedbackTexts.GoalEdit.DraftBack, back.Find("[role=status]").TextContent);
        Save(back);
        Assert.Equal(CreatedAt, goals.Changed[^1].Goal.BasedOn);
        Assert.NotNull(back.Find(".goal-changed"));
    }

    // Another call of the app noticed that the login ran out, the user never pressed save.
    [Fact]
    public async Task LoginRanOutElsewhere_KeepsTheEntriesToo()
    {
        var page = Open(Csharp);
        page.Find("#goal-name").Input("C# 2");
        watch.Report();

        Navigation.NavigateTo("login");
        Assert.EndsWith("/login", Navigation.Uri, StringComparison.Ordinal);
        await DisposeComponentsAsync();
        watch.Reset();

        Assert.Equal("C# 2", Value(RenderPage(Csharp.Id), "#goal-name"));
    }

    [Fact]
    public async Task AnotherAccount_NeverSeesTheEntries()
    {
        var page = Open(Csharp);
        goals.Changes.Enqueue(CallOutcome<LearningGoalInfo>.SignedOut);
        page.Find("#goal-name").Input("Geheim");
        Save(page);
        await DisposeComponentsAsync();

        drafts.Claim("anna");

        var back = RenderPage(Csharp.Id);
        Assert.Equal("C# lernen", Value(back, "#goal-name"));
        Assert.Empty(back.FindAll(".goal-draft"));
    }

    // The draft waits when the goal can't be loaded right after the login.
    [Fact]
    public async Task Draft_SurvivesAFailedLoad()
    {
        var page = Open(Csharp);
        goals.Changes.Enqueue(CallOutcome<LearningGoalInfo>.SignedOut);
        page.Find("#goal-name").Input("C# 2");
        Save(page);
        await DisposeComponentsAsync();

        goals.Loads.Clear();
        goals.Loads.Enqueue(CallOutcome<LearningGoalInfo>.Failed());
        goals.Loads.Enqueue(CallOutcome<LearningGoalInfo>.Ok(Csharp));
        RenderPage(Csharp.Id);
        await DisposeComponentsAsync();

        Assert.Equal("C# 2", Value(RenderPage(Csharp.Id), "#goal-name"));
    }

    // After the logout there is nobody to ask, the button loads the start page anew.
    [Fact]
    public void AfterTheLogout_AsksNothing()
    {
        var page = Open(Csharp);
        page.Find("#goal-name").Input("C# 2");
        authorization.SetNotAuthorized();

        Navigation.NavigateTo("");

        Assert.Empty(page.FindAll(".leave-question"));
        Assert.False(Lock(page).ConfirmExternalNavigation);
    }

    private static CallOutcome<LearningGoalInfo> Stored(LearningGoalInfo goal, DateTime at) =>
        CallOutcome<LearningGoalInfo>.Ok(goal with { UpdatedAt = at });

    private IRenderedComponent<GoalEdit> Open(LearningGoalInfo goal)
    {
        goals.Loads.Enqueue(CallOutcome<LearningGoalInfo>.Ok(goal));
        return RenderPage(goal.Id);
    }

    private IRenderedComponent<GoalEdit> RenderPage(Guid id)
    {
        Navigation.NavigateTo(GoalEdit.PathOf(id));
        return Render<GoalEdit>(parameters => parameters.Add(page => page.Id, id));
    }

    private static void Save(IRenderedComponent<GoalEdit> page) => page.Find("form").Submit();

    private static string? Value(IRenderedComponent<GoalEdit> page, string selector) => page.Find(selector).GetAttribute("value");

    private static NavigationLock Lock(IRenderedComponent<GoalEdit> page) => page.FindComponent<NavigationLock>().Instance;

    // bUnit only knows the reference of a freshly rendered element, look a field up before changing it.
    private void AssertFocused(string referenceId)
    {
        Assert.Equal(referenceId, Assert.IsType<ElementReference>(Focused.Last().Arguments[0]).Id);
    }

    private IEnumerable<JSRuntimeInvocation> Focused =>
        JSInterop.Invocations.Where(call => call.Identifier.EndsWith("focus", StringComparison.Ordinal));

    private static string ReferenceId(IElement element) =>
        element.Attributes.Single(attribute => attribute.Name.Equals("blazor:elementReference", StringComparison.OrdinalIgnoreCase)).Value;
}