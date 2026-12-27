using Bunit;

using Edvaniq.Client.Core;
using Edvaniq.Client.UI.Feedback;
using Edvaniq.Client.UI.Pages;

using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Client.UnitTests;

// #281: the overview names each goal with kind and date and leads to its material, and without a goal it leads to the
// assistant.
public sealed class GoalListTests : BunitContext
{
    private const string TraceId = "4bf92f3577b34da6a3ce929d0e0e4736";

    private static readonly LearningGoalInfo Bio = new(
        Guid.NewGuid(), "ExamPreparation", "Biologie-Klausur", "Klausur", new DateOnly(2027, 3, 1), "UpperSecondary", "de", null,
        DateTime.UnixEpoch, InPlan: true);

    private static readonly LearningGoalInfo Csharp = new(
        Guid.NewGuid(), "FreeLearning", "C# lernen", null, null, null, "de", null, DateTime.UnixEpoch, InPlan: false);

    private readonly FakeLearningGoals goals = new();
    private readonly FakeReturnSignal signal = new();
    private readonly FakeTodayPlan plans = new();

    public GoalListTests()
    {
        Services.AddSingleton<ILearningGoals>(goals);
        Services.AddSingleton<IReturnSignal>(signal);
        Services.AddSingleton<ITodayPlan>(plans);
        JSInterop.Mode = JSRuntimeMode.Loose;
        SetRendererInfo(new RendererInfo("WebAssembly", isInteractive: true));
    }

    // AC1: name, kind and date, and the way to material and topics.
    [Theory]
    [InlineData("de-DE")]
    [InlineData("ja-JP")]
    [InlineData("")]
    public void Goals_ShowNameKindAndDate(string culture)
    {
        using var _ = Cultures.Use(culture);
        goals.List(Bio, Csharp);

        var page = Render<GoalList>();

        var cards = page.FindAll(".goal-card");
        Assert.Equal(2, cards.Count);
        Assert.Equal("Biologie-Klausur", cards[0].QuerySelector("h2")!.TextContent);
        Assert.Equal(FeedbackTexts.Goal.ExamPreparation, cards[0].QuerySelector(".goal-kind")!.TextContent);
        Assert.Equal("Klausur am 1. März 2027", cards[0].QuerySelector(".goal-exam")!.TextContent);
        Assert.Equal("C# lernen", cards[1].QuerySelector("h2")!.TextContent);
        Assert.Equal(FeedbackTexts.Goal.FreeLearning, cards[1].QuerySelector(".goal-kind")!.TextContent);
        Assert.Null(cards[1].QuerySelector(".goal-exam"));
        Assert.Equal("lernziele/neu", page.Find(".state-actions a").GetAttribute("href"));
    }

    // #521: a goal whose exam is over, or that is completed, doesn't look like a running one
    [Fact]
    public void Status_IsNamed_OnceTheExamIsOver()
    {
        goals.List(Csharp, Bio with { Status = LearningGoalValues.NeedsDecision }, Bio with { Id = Guid.NewGuid(), Status = LearningGoalValues.Completed });

        var page = Render<GoalList>();

        Assert.Equal([null, "Termin vorbei", "Beendet"], page.FindAll(".goal-card").Select(card => card.QuerySelector(".goal-status")?.TextContent));
    }

    // #515: what Planning gives the goal of today's budget
    [Theory]
    [InlineData(20, "Anteil an deiner Lernzeit heute: 20 Minuten")]
    [InlineData(1, "Anteil an deiner Lernzeit heute: 1 Minute")]
    [InlineData(0, "Heute ist hier nichts eingeplant.")]
    [InlineData(null, null)]
    public void Share_IsThereForEveryPlannedGoal(int? minutes, string? text)
    {
        goals.List(Bio, Csharp);
        plans.Answer(Planned(new PlanGoal(Bio.Id, Bio.Name, Bio.ExamDate, 40) { MinutesToday = minutes }));

        var page = Render<GoalList>();

        Assert.Equal([text, null], page.FindAll(".goal-card").Select(card => card.QuerySelector(".goal-share")?.TextContent));
    }

    // Planning may still list a goal the overview already shows as over
    [Theory]
    [InlineData(LearningGoalValues.Completed, 0)]
    [InlineData(LearningGoalValues.NeedsDecision, null)]
    [InlineData(null, null)]
    public void Share_IsLeftOut_OnceTheGoalIsOver(string? status, int? daysToExam)
    {
        goals.List(Bio with { Status = status ?? Bio.Status });
        plans.Answer(Planned(new PlanGoal(Bio.Id, Bio.Name, Bio.ExamDate, daysToExam) { MinutesToday = 0 }));

        Assert.Empty(Render<GoalList>().FindAll(".goal-share"));
    }

    [Fact]
    public void WithoutThePlan_OnlyTheShareIsMissing()
    {
        goals.List(Bio);
        plans.Gate = new TaskCompletionSource();
        plans.Answer(CallOutcome<TodayPlan>.Failed(TraceId));

        var page = Render<GoalList>();
        Assert.Single(page.FindAll(".goal-card"));
        plans.Gate.SetResult();

        page.WaitForAssertion(() => Assert.Equal(1, plans.Calls));
        Assert.Single(page.FindAll(".goal-card"));
        Assert.Empty(page.FindAll(".goal-share, .connection-problem"));
    }

    // #532: every goal leads to its own material.
    [Fact]
    public void EveryGoal_LeadsToItsMaterial()
    {
        goals.List(Csharp, Bio);

        var page = Render<GoalList>();

        var cards = page.FindAll(".goal-card");
        Assert.Equal($"themen?lernziel={Csharp.Id}", cards[0].QuerySelector("a.goal-material")!.GetAttribute("href"));
        var material = cards[1].QuerySelector("a.goal-material")!;
        Assert.Equal($"themen?lernziel={Bio.Id}", material.GetAttribute("href"));
        Assert.Equal(FeedbackTexts.GoalList.Material, material.TextContent.Trim());
        Assert.StartsWith(FeedbackTexts.GoalList.Material, material.GetAttribute("aria-label"));
    }

    // #517: every goal can be changed, the label says which one.
    [Fact]
    public void EveryGoal_LeadsToItsEditing()
    {
        goals.List(Bio, Csharp);

        var page = Render<GoalList>();

        var links = page.FindAll(".goal-card a[href$='/bearbeiten']");
        Assert.Equal(
            [($"lernziele/{Bio.Id}/bearbeiten", "Bearbeiten: Biologie-Klausur"), ($"lernziele/{Csharp.Id}/bearbeiten", "Bearbeiten: C# lernen")],
            links.Select(link => (link.GetAttribute("href"), link.GetAttribute("aria-label"))));
    }

    // #280 AC3: skipping the material ends here with a hint how to catch up
    [Fact]
    public void BackFromTheAssistantWithoutMaterial_SaysHowToCatchUp()
    {
        goals.List(Bio);
        Services.GetRequiredService<NavigationManager>().NavigateTo(GoalList.MaterialLaterHref);

        var page = Render<GoalList>();

        Assert.Equal(FeedbackTexts.GoalList.MaterialLater, page.Find(".goal-material-later p").TextContent);
        Assert.Equal($"themen?lernziel={Bio.Id}", page.Find(".goal-card a.goal-material").GetAttribute("href"));
    }

    [Fact]
    public void OpenedAnyOtherWay_GivesNoMaterialHint()
    {
        goals.List(Bio);

        var page = Render<GoalList>();

        Assert.NotEmpty(page.FindAll(".goal-card"));
        Assert.Empty(page.FindAll(".goal-material-later"));
    }

    // #522 AC2: after a deletion the goals left are there, or the way to a new one
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AfterDeletingAGoal_SaysSo_AndShowsWhatIsLeft(bool another)
    {
        goals.List(another ? [Csharp] : []);
        Services.GetRequiredService<NavigationManager>().NavigateTo(GoalList.DeletedHref);

        var page = Render<GoalList>();

        Assert.Contains(FeedbackTexts.GoalDeletion.Deleted, page.Find("[role=status] .goal-deleted").TextContent);
        Assert.Equal(another ? ["C# lernen"] : [], page.FindAll(".goal-name").Select(name => name.TextContent));
        Assert.Equal(another ? 0 : 1, page.FindAll(".empty-state").Count);
        Assert.Equal("lernziele/neu", page.Find(".state-actions a").GetAttribute("href"));
    }

    [Fact]
    public void OpenedAnyOtherWay_SaysNothingAboutADeletion()
    {
        goals.List(Bio);

        Assert.Empty(Render<GoalList>().FindAll(".goal-deleted"));
    }

    // #294: the topic directory is there from the goal at any time.
    [Fact]
    public void EveryGoal_LeadsToItsTopicDirectory()
    {
        goals.List(Csharp, Bio);

        var page = Render<GoalList>();

        var cards = page.FindAll(".goal-card");
        var directory = cards[1].QuerySelector($"a[href='themen/verzeichnis?lernziel={Bio.Id}']")!;
        Assert.Equal(FeedbackTexts.TopicDirectory.Link, directory.TextContent.Trim());
        Assert.Equal($"{FeedbackTexts.TopicDirectory.Link}: {Bio.Name}", directory.GetAttribute("aria-label"));
        Assert.NotNull(cards[0].QuerySelector($"a[href='themen/verzeichnis?lernziel={Csharp.Id}']"));
    }

    [Fact]
    public void ExamWithoutDate_SaysSo()
    {
        goals.List(Bio with { ExamType = "Ihk", ExamDate = null });

        var page = Render<GoalList>();

        Assert.Equal("IHK-Prüfung, noch ohne Termin", page.Find(".goal-exam").TextContent);
    }

    // A kind or exam type Planning adds later shows as it comes rather than breaking the list.
    [Fact]
    public void UnknownValues_ShowAsTheyCome()
    {
        goals.List(Bio with { Kind = "Somethingnew" }, Csharp with { Kind = "ExamPreparation", ExamType = "Abitur" });

        var page = Render<GoalList>();

        Assert.Equal("Somethingnew", page.FindAll(".goal-kind")[0].TextContent);
        Assert.Equal("Abitur, noch ohne Termin", page.Find(".goal-exam").TextContent);
    }

    // AC2: without a goal a hint says so and a button leads to the assistant.
    [Fact]
    public void WithoutGoals_LeadsToTheAssistant()
    {
        var page = Render<GoalList>();

        var empty = page.Find("[role=status] .empty-state");
        Assert.Contains(FeedbackTexts.GoalList.Empty, empty.TextContent);
        var create = page.Find(".state-actions a.button");
        Assert.Equal(FeedbackTexts.GoalList.Create, create.TextContent);
        Assert.Equal("lernziele/neu", create.GetAttribute("href"));
        Assert.Empty(page.FindAll(".goal-card"));
    }

    [Fact]
    public void Failure_ShowsTheProblem_AndRetryLoadsAgain()
    {
        goals.List(CallOutcome<IReadOnlyList<LearningGoalInfo>>.Failed(TraceId)).List(Bio);

        var page = Render<GoalList>();

        var problem = page.Find("[role=status] .connection-problem");
        Assert.Contains(FeedbackTexts.GoalList.LoadFailed, problem.TextContent);
        Assert.Contains(TraceId, problem.TextContent);

        page.Find(".state-actions button").Click();

        page.WaitForAssertion(() => Assert.Single(page.FindAll(".goal-card")));
    }

    // The shell says the login ran out (#197), the page adds nothing of its own.
    [Fact]
    public void SignedOut_ShowsNothingOfItsOwn()
    {
        goals.List(CallOutcome<IReadOnlyList<LearningGoalInfo>>.SignedOut);

        var page = Render<GoalList>();

        Assert.Equal("", page.Find("[role=status]").TextContent.Trim());
        Assert.Empty(page.FindAll(".state-actions"));
    }

    // Back on the page, a goal made on another device shows, without a loading hint in between.
    [Fact]
    public void Return_ShowsNewGoals()
    {
        goals.List(Bio).List(Bio, Csharp);
        var page = Render<GoalList>();
        Assert.Single(page.FindAll(".goal-card"));

        signal.Return();

        page.WaitForAssertion(() => Assert.Equal(2, page.FindAll(".goal-card").Count));
    }

    private static TodayPlan Planned(params PlanGoal[] planned) => new(new DateOnly(2027, 1, 20), [], null, true, [], []) { Goals = planned };
}