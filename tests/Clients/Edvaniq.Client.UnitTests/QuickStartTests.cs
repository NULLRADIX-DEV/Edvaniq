using Bunit;
using Bunit.TestDoubles;

using Edvaniq.Client.Core;
using Edvaniq.Client.UI.Feedback;
using Edvaniq.Client.UI.Pages;
using Edvaniq.Client.UI.Shell;

using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Client.UnitTests;

// #564: from one topic straight to its learning texts
public sealed class QuickStartTests : BunitContext
{
    private readonly FakeLearningGoals goals = new();
    private readonly FakeTopicOutlines outlines = new();
    private readonly Drafts drafts = new();

    public QuickStartTests()
    {
        drafts.Claim("ben");
        Services.AddSingleton<ILearningGoals>(goals);
        Services.AddSingleton<ITopicOutlines>(outlines);
        Services.AddSingleton<IDemo>(new FakeDemo());
        Services.AddSingleton<ITopicEntries>(new FakeTopicEntries());
        Services.AddSingleton<ILearningMaterial>(new FakeLearningMaterial());
        Services.AddSingleton(drafts);
        JSInterop.Mode = JSRuntimeMode.Loose;
        SetRendererInfo(new RendererInfo("WebAssembly", isInteractive: true));
    }

    private BunitNavigationManager Navigation => Services.GetRequiredService<BunitNavigationManager>();

    [Fact]
    public void OneTopic_CreatesTheGoal_AndLeadsToItsTexts()
    {
        var goal = Goal("Java");
        goals.Create(CallOutcome<LearningGoalInfo>.Ok(goal));
        outlines.Requests.Enqueue(Accepted(goal.Id));
        var page = Render<GoalWizard>();

        Start(page, " Java ");

        Assert.Equal(new NewLearningGoal("FreeLearning", "Java", null, null, null, "de", null), Assert.Single(goals.Created));
        Assert.Equal(new OutlineRequest(goal.Id, "Java", null, OutlineValues.DirectWeeks, Direct: true), Assert.Single(outlines.Requested));
        Assert.EndsWith(GoalOutline.PathOf(goal.Id), Navigation.Uri, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("  ", FeedbackTexts.QuickStart.TopicMissing)]
    [InlineData("012345678901234567890123456789012345678901234567890123456789012345678901234567890", FeedbackTexts.Outline.TooLong)]
    public void TopicThatDoesntWork_IsSaidAtTheField(string topic, string message)
    {
        var page = Render<GoalWizard>();

        Start(page, topic);

        Assert.Empty(goals.Created);
        Assert.Contains(message, page.Find("#quick-start-topic-error").TextContent);
        Assert.Contains("quick-start-note", page.Find("#quick-start-topic").GetAttribute("aria-describedby")!.Split(' '));
    }

    // The goal is there already, only the rest runs again
    [Fact]
    public void Limit_IsSaid_AndTheNextTryUsesTheSameGoal()
    {
        var goal = Goal("Java");
        goals.Create(CallOutcome<LearningGoalInfo>.Ok(goal));
        outlines.Requests.Enqueue(new CallOutcome<TopicOutline>(CallResult.Limited, Messages: ["Dein Kontingent ist aufgebraucht."]));
        outlines.Requests.Enqueue(Accepted(goal.Id));
        var page = Render<GoalWizard>();

        Start(page, "Java");
        Assert.Contains("Dein Kontingent ist aufgebraucht.", page.Find(".quick-start-limited").TextContent);
        page.Find(".quick-start form").Submit();

        Assert.Single(goals.Created);
        Assert.Empty(goals.Changed);
        Assert.Equal([goal.Id, goal.Id], outlines.Requested.Select(request => request.LearningGoalId));
        Assert.EndsWith(GoalOutline.PathOf(goal.Id), Navigation.Uri, StringComparison.Ordinal);
    }

    [Fact]
    public void AnotherTopicAfterAFailure_RenamesTheGoal()
    {
        var goal = Goal("Jawa");
        goals.Create(CallOutcome<LearningGoalInfo>.Ok(goal));
        goals.Changes.Enqueue(CallOutcome<LearningGoalInfo>.Ok(goal with { Name = "Java" }));
        outlines.Requests.Enqueue(CallOutcome<TopicOutline>.Failed());
        outlines.Requests.Enqueue(Accepted(goal.Id));
        var page = Render<GoalWizard>();

        Start(page, "Jawa");
        Assert.Contains(FeedbackTexts.QuickStart.Failed, page.Find(".quick-start-status").TextContent);
        Start(page, "Java");

        Assert.Single(goals.Created);
        Assert.Equal((goal.Id, "Java"), (Assert.Single(goals.Changed).Id, goals.Changed[0].Goal.Name));
        Assert.Equal("Java", outlines.Requested[^1].Subject);
    }

    [Fact]
    public void OutlineOfAnotherGoalRunning_IsSaid()
    {
        outlines.Requests.Enqueue(Accepted(Guid.NewGuid()));
        var page = Render<GoalWizard>();

        Start(page, "Java");

        Assert.Contains(FeedbackTexts.Outline.OtherGoal, page.Find(".quick-start-other").TextContent);
        Assert.DoesNotContain("themengeruest", Navigation.Uri, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SignedOut_KeepsTheTopic_ForAfterTheLogin()
    {
        goals.Create(CallOutcome<LearningGoalInfo>.SignedOut);
        var page = Render<GoalWizard>();
        Start(page, "Java");
        Assert.Contains(FeedbackTexts.Goal.Kept, page.Find(".quick-start-kept").TextContent);

        await DisposeComponentsAsync();

        Assert.Equal("Java", Render<GoalWizard>().Find("#quick-start-topic").GetAttribute("value"));
    }

    [Fact]
    public void FurtherSteps_LeaveTheQuickStartOut()
    {
        var page = Render<GoalWizard>();
        page.Find("#goal-kind-FreeLearning").Change("FreeLearning");

        page.Find(".goal-form").Submit();

        Assert.Empty(page.FindAll(".quick-start, .goal-or"));
    }

    private static void Start(IRenderedComponent<GoalWizard> page, string topic)
    {
        page.Find("#quick-start-topic").Input(topic);
        page.Find(".quick-start form").Submit();
    }

    private static LearningGoalInfo Goal(string name) =>
        new(Guid.NewGuid(), LearningGoalValues.FreeLearning, name, null, null, null, "de", null, DateTime.UnixEpoch);

    private static CallOutcome<TopicOutline> Accepted(Guid goal) => CallOutcome<TopicOutline>.Ok(
        new TopicOutline(Guid.NewGuid(), goal, "Java", null, OutlineValues.DirectWeeks, OutlineStatus.Pending, [], Direct: true));
}