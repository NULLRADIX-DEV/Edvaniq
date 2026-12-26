using Bunit;
using Bunit.TestDoubles;

using Edvaniq.Client.Core;
using Edvaniq.Client.UI.Feedback;
using Edvaniq.Client.UI.OpenSource;
using Edvaniq.Client.UI.Pages;
using Edvaniq.Client.UI.Shell;

using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Client.UnitTests;

// #557: the demo learning goal with one click
public sealed class DemoStartTests : BunitContext
{
    private const string TraceId = "4bf92f3577b34da6a3ce929d0e0e4736";

    private static readonly LearningGoalInfo Mine = Goal();
    private static readonly LearningGoalInfo Theirs = Goal();

    private readonly FakeLearningGoals goals = new();
    private readonly FakeDemo demo = new();
    private readonly Drafts drafts = new();

    public DemoStartTests()
    {
        drafts.Claim("ben");
        goals.Create(CallOutcome<LearningGoalInfo>.Ok(Mine));
        Services.AddSingleton<ILearningGoals>(goals);
        Services.AddSingleton<IDemo>(demo);
        Services.AddSingleton<ITopicOutlines>(new FakeTopicOutlines());
        Services.AddSingleton<ITopicEntries>(new FakeTopicEntries());
        Services.AddSingleton<ILearningMaterial>(new FakeLearningMaterial());
        Services.AddSingleton(drafts);
        JSInterop.Mode = JSRuntimeMode.Loose;
        SetRendererInfo(new RendererInfo("WebAssembly", isInteractive: true));
    }

    private string Address => Services.GetRequiredService<BunitNavigationManager>().Uri;

    [Fact]
    public void OneClick_MakesTheMarkedGoal_AndLeadsToItsTopics()
    {
        var page = Render<GoalWizard>();
        Assert.Contains(FeedbackTexts.Demo.Create, Button(page));

        Click(page);

        Assert.Equal(
            new NewLearningGoal("FreeLearning", "Demo: Suchen und Sortieren", null, null, null, "de", null), Assert.Single(goals.Created));
        Assert.Equal([Mine.Id], demo.Created);
        AssertAt(Mine.Id);
    }

    // AC3
    [Fact]
    public async Task DoubleClick_MakesOneGoal_AndOneDemo()
    {
        demo.Hold = new TaskCompletionSource();
        var page = Render<GoalWizard>();

        Click(page);
        Assert.Contains(FeedbackTexts.Demo.Creating, Button(page));
        Click(page);
        await page.InvokeAsync(demo.Hold.SetResult);

        page.WaitForAssertion(() => AssertAt(Mine.Id));
        Assert.Single(goals.Created);
        Assert.Single(demo.Created);
    }

    [Fact]
    public void DemoThatIsThere_IsOpened_NotMadeAgain()
    {
        demo.Finds.Enqueue(FakeDemo.In(Theirs.Id));
        goals.Loads.Enqueue(CallOutcome<LearningGoalInfo>.Ok(Theirs));
        var page = Render<GoalWizard>();
        Assert.Contains(FeedbackTexts.Demo.Open, Button(page));

        Click(page);

        Assert.Empty(goals.Created);
        Assert.Empty(demo.Created);
        AssertAt(Theirs.Id);
    }

    // Content still has the old demo, Planning has lost its goal already
    [Fact]
    public void GoalJustDeleted_ANewDemoIsPossibleRightAway()
    {
        demo.Finds.Enqueue(FakeDemo.In(Theirs.Id));
        goals.Loads.Enqueue(new CallOutcome<LearningGoalInfo>(CallResult.NotFound));
        var page = Render<GoalWizard>();
        Assert.Contains(FeedbackTexts.Demo.Create, Button(page));

        Click(page);

        Assert.Equal([Mine.Id], demo.Created);
        AssertAt(Mine.Id);
    }

    [Fact]
    public void DemoWithoutMaterial_IsMadeAnew()
    {
        demo.Finds.Enqueue(FakeDemo.In(Theirs.Id, hasMaterial: false));
        var page = Render<GoalWizard>();

        Click(page);

        AssertAt(Mine.Id);
    }

    [Theory]
    [InlineData(CallResult.Ok)]
    [InlineData(CallResult.Failed)]
    [InlineData(CallResult.Limited)]
    public void AnotherTabWasFaster_ItsDemoOpens_AndTheEmptyGoalGoes(CallResult deletion)
    {
        demo.Creates.Enqueue(FakeDemo.In(Theirs.Id));
        goals.Deletions.Enqueue(new CallOutcome<bool>(deletion));
        var page = Render<GoalWizard>();

        Click(page);

        Assert.Equal([(Mine.Id, (bool?)null)], goals.Deleted);
        AssertAt(Theirs.Id);
    }

    // By now the user may have put something into the goal of the first try
    [Fact]
    public void GoalOfAnEarlierTry_IsNeverDeleted()
    {
        demo.Creates.Enqueue(new CallOutcome<DemoInfo>(CallResult.Limited, Messages: ["Warte kurz."]));
        demo.Creates.Enqueue(FakeDemo.In(Theirs.Id));
        var page = Render<GoalWizard>();

        Click(page);
        Click(page);

        Assert.Empty(goals.Deleted);
        AssertAt(Theirs.Id);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LostAnswer_AsksForTheDemo_AndDeletesNothing(bool own)
    {
        var arrived = own ? Mine : Theirs;
        demo.Finds.Enqueue(new CallOutcome<DemoInfo>(CallResult.NotFound));
        demo.Finds.Enqueue(new CallOutcome<DemoInfo>(CallResult.NotFound));
        demo.Finds.Enqueue(FakeDemo.In(arrived.Id));
        goals.Loads.Enqueue(CallOutcome<LearningGoalInfo>.Ok(arrived));
        demo.Creates.Enqueue(CallOutcome<DemoInfo>.Failed());
        var page = Render<GoalWizard>();

        Click(page);

        Assert.Empty(goals.Deleted);
        AssertAt(arrived.Id);
    }

    [Fact]
    public void Failure_IsSaid_AndTheNextTryUsesTheSameGoal()
    {
        demo.Creates.Enqueue(CallOutcome<DemoInfo>.Failed(TraceId));
        demo.Creates.Enqueue(FakeDemo.In(Mine.Id));
        var page = Render<GoalWizard>();

        Click(page);
        Assert.Contains(FeedbackTexts.Demo.Failed, Status(page));
        Assert.Contains(TraceId, Status(page));
        Assert.Empty(goals.Deleted);
        Click(page);

        Assert.Single(goals.Created);
        Assert.Equal([Mine.Id, Mine.Id], demo.Created);
        AssertAt(Mine.Id);
    }

    [Theory]
    [InlineData("Zu viele Anfragen in kurzer Zeit.", "Zu viele Anfragen in kurzer Zeit.")]
    [InlineData(null, FeedbackTexts.Limit.Reached)]
    public void Limit_IsSaidInItsOwnWords(string? sentence, string shown)
    {
        demo.Creates.Enqueue(new CallOutcome<DemoInfo>(CallResult.Limited, Messages: sentence is null ? [] : [sentence]));
        var page = Render<GoalWizard>();

        Click(page);

        Assert.Contains(shown, Status(page));
        Assert.DoesNotContain(FeedbackTexts.Connection.Advice, Status(page));
    }

    [Fact]
    public void GoalThatCantBeSaved_IsSaid()
    {
        goals.Create(CallOutcome<LearningGoalInfo>.Failed(TraceId));
        demo.Creates.Enqueue(new CallOutcome<DemoInfo>(CallResult.NotFound));
        var page = Render<GoalWizard>();

        Click(page);

        Assert.Contains(FeedbackTexts.Demo.Failed, Status(page));
        Assert.Contains(TraceId, Status(page));
        Assert.Equal([Mine.Id], demo.Created);
    }

    [Fact]
    public void GoalOfTheFirstTryGone_ANewOneTakesItsPlace()
    {
        demo.Creates.Enqueue(CallOutcome<DemoInfo>.Failed());
        demo.Creates.Enqueue(new CallOutcome<DemoInfo>(CallResult.NotFound));
        demo.Creates.Enqueue(FakeDemo.In(Mine.Id));
        var page = Render<GoalWizard>();

        Click(page);
        Click(page);

        Assert.Equal(2, goals.Created.Count);
        Assert.Equal(3, demo.Created.Count);
        AssertAt(Mine.Id);
    }

    [Fact]
    public void GoalNeverFound_StopsAfterTheSecondRound()
    {
        demo.Creates.Enqueue(new CallOutcome<DemoInfo>(CallResult.NotFound));
        var page = Render<GoalWizard>();

        Click(page);

        Assert.Equal(2, demo.Created.Count);
        Assert.Contains(FeedbackTexts.Demo.TryAgain, Status(page));
    }

    [Fact]
    public async Task SignedOut_KeepsTheGoal_ForAfterTheLogin()
    {
        demo.Creates.Enqueue(CallOutcome<DemoInfo>.SignedOut);
        demo.Creates.Enqueue(FakeDemo.In(Mine.Id));
        var page = Render<GoalWizard>();
        Click(page);
        Assert.Equal("", Status(page).Trim());

        await DisposeComponentsAsync();
        Click(Render<GoalWizard>());

        Assert.Single(goals.Created);
        AssertAt(Mine.Id);
    }

    // Asking first must not cost a goal
    [Fact]
    public void LookingForTheDemoFails_NothingIsMade()
    {
        demo.Finds.Enqueue(CallOutcome<DemoInfo>.Failed(TraceId));
        var page = Render<GoalWizard>();
        Assert.Equal("", Status(page).Trim());

        Click(page);

        Assert.Contains(FeedbackTexts.Demo.Failed, Status(page));
        Assert.Empty(goals.Created);
    }

    // AC4
    [Fact]
    public void AuthorAndLicense_StandAtTheButton_AsInTheLicenseList()
    {
        var page = Render<GoalWizard>();

        Assert.Equal("Material: Edvaniq-Team, Lizenz CC0 1.0 (gemeinfrei).", page.Find("#demo-source").TextContent);
        Assert.Equal("demo-source", page.Find(".demo-open").GetAttribute("aria-describedby"));
        var entry = Assert.Single(LicenseNotices.EmbeddedList().Split('\n'), line => line.StartsWith("| Demo-Material ", StringComparison.Ordinal));
        Assert.Contains("| CC0-1.0 |", entry);
        Assert.Contains("vom Edvaniq-Team", entry);
    }

    [Fact]
    public void FurtherSteps_LeaveTheDemoOut()
    {
        var page = Render<GoalWizard>();
        page.Find("#goal-kind-FreeLearning").Change("FreeLearning");

        page.Find(".goal-form").Submit();

        Assert.Empty(page.FindAll(".demo-start"));
    }

    private static void Click(IRenderedComponent<GoalWizard> page) => page.Find(".demo-open").Click();

    private static string Button(IRenderedComponent<GoalWizard> page) => page.Find(".demo-open").TextContent;

    private static string Status(IRenderedComponent<GoalWizard> page) => page.Find(".demo-status").TextContent;

    private void AssertAt(Guid goal) => Assert.EndsWith(GoalStartPage.PathOf(goal), Address, StringComparison.Ordinal);

    private static LearningGoalInfo Goal() =>
        new(Guid.NewGuid(), LearningGoalValues.FreeLearning, "Demo: Suchen und Sortieren", null, null, null, "de", null, DateTime.UnixEpoch);
}