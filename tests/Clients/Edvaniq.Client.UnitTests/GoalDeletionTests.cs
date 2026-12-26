using Bunit;
using Bunit.TestDoubles;

using Edvaniq.Client.Core;
using Edvaniq.Client.UI.Feedback;
using Edvaniq.Client.UI.Pages;
using Edvaniq.Client.UI.Shell;

using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Client.UnitTests;

// #522: own cards stay by default, and a missing answer is no dead end
public sealed class GoalDeletionTests : BunitContext
{
    private const string TraceId = "4bf92f3577b34da6a3ce929d0e0e4736";

    private static readonly Guid Cells = Guid.NewGuid();
    private static readonly Guid Membrane = Guid.NewGuid();
    private static readonly Guid Hidden = Guid.NewGuid();
    private static readonly Guid Elsewhere = Guid.NewGuid();

    private static readonly LearningGoalInfo Bio = Goal("Biologie");
    private static readonly LearningGoalInfo Csharp = Goal("C# lernen");

    private readonly FakeCards cards = new();
    private readonly FakeLearningGoals goals = new();
    private readonly FakeTopicDirectory directory = new()
    {
        Topics = CallOutcome<IReadOnlyList<TopicInfo>>.Ok(
        [
            new(Cells, "Zelle", [new SubtopicInfo(Membrane, "Membran")], LearningGoalId: Bio.Id),
            new(Hidden, "Genetik", [], Hidden: true, LearningGoalId: Bio.Id),
            new(Elsewhere, "Schleifen", [], LearningGoalId: Csharp.Id),
        ]),
    };

    public GoalDeletionTests()
    {
        goals.Loads.Enqueue(CallOutcome<LearningGoalInfo>.Ok(Bio));
        Services.AddSingleton<ICards>(cards);
        Services.AddSingleton<ILearningGoals>(goals);
        Services.AddSingleton<ITopicDirectory>(directory);
        Services.AddSingleton<IReturnSignal>(new FakeReturnSignal());
        AddAuthorization().SetAuthorized("ben");
        JSInterop.Mode = JSRuntimeMode.Loose;
    }

    private BunitNavigationManager Navigation => Services.GetRequiredService<BunitNavigationManager>();

    // AC1
    [Fact]
    public void Warning_NamesEverythingThatGoes_AndDeletesNothingYet()
    {
        var page = Ask();

        Assert.Equal("„Biologie“ löschen?", page.Find(".goal-delete h2").TextContent);
        Assert.Equal(
            [
                "dein Material",
                "alle Themen, auch selbst angelegte",
                "Fragen, Zusammenfassungen und die Karten daraus",
                "dein Lernstand und dein Fortschritt",
            ],
            page.FindAll(".goal-delete-warning li").Select(item => item.TextContent));
        Assert.Contains(FeedbackTexts.MaterialList.NoWayBack, page.Find(".goal-delete-warning").TextContent);
        Assert.Empty(goals.Deleted);
    }

    [Fact]
    public void Cancel_ClosesTheWarning_AndDeletesNothing()
    {
        var page = Ask();

        page.Find(".goal-delete-cancel").Click();

        Assert.Empty(page.FindAll(".goal-delete-warning"));
        Assert.NotNull(page.Find(".goal-delete-open"));
        Assert.Empty(goals.Deleted);
    }

    [Fact]
    public void Escape_ClosesTheWarning_AndDeletesNothing()
    {
        var page = Ask();

        page.Find("#goal-delete-heading").KeyDown("Escape");

        Assert.Empty(page.FindAll(".goal-delete-warning"));
        Assert.NotNull(page.Find(".goal-delete-open"));
        Assert.Empty(goals.Deleted);
    }

    [Fact]
    public async Task Escape_DoesNothing_WhileTheGoalIsDeleted()
    {
        goals.HoldDeletion = new TaskCompletionSource();
        var page = Ask();
        var deleting = page.Find(".goal-delete-confirm").ClickAsync();

        await page.Find(".goal-delete-confirm").KeyDownAsync("Escape");

        Assert.Equal(FeedbackTexts.MaterialList.Deleting, page.Find(".goal-delete-confirm").TextContent);
        goals.HoldDeletion.SetResult();
        await deleting;
    }

    // Subtopics and hidden topics go with the goal, other goals keep theirs
    [Fact]
    public void Question_CountsTheCardsOfThisGoal_AndKeepsThemByDefault()
    {
        Own((Cells, 1), (Membrane, 2), (Hidden, 3), (Elsewhere, 7));

        var page = Ask();

        Assert.Equal("Zu diesem Lernziel gibt es 6 Karten von dir. Was soll mit ihnen passieren?", page.Find(".goal-delete legend").TextContent);
        Assert.True(Choice(page, "keep").HasAttribute("checked"));
        Assert.Empty(page.Find(".goal-delete-cards").TextContent.Trim());
    }

    [Fact]
    public void Question_WordsASingleCard()
    {
        Own((Cells, 1));

        Assert.Equal("Zu diesem Lernziel gibt es eine Karte von dir. Was soll mit ihr passieren?", Ask().Find(".goal-delete legend").TextContent);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Choice_GoesAlongWithTheDeletion(bool deleteOwnCards)
    {
        Own((Cells, 2));
        var page = Ask();
        if (deleteOwnCards)
        {
            Choice(page, "delete").Change("delete");
        }

        Confirm(page);

        Assert.Equal([(Bio.Id, (bool?)deleteOwnCards)], goals.Deleted);
    }

    [Fact]
    public void WithoutOwnCards_NobodyIsAsked()
    {
        Own((Elsewhere, 2));
        var page = Ask();
        Assert.Empty(page.FindAll(".goal-delete legend"));
        Assert.Empty(page.Find(".goal-delete-cards").TextContent.Trim());

        Confirm(page);

        Assert.Equal([(Bio.Id, (bool?)null)], goals.Deleted);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void UnknownCards_AreSaidToStay(bool topicsFail)
    {
        Own((Cells, 2));
        if (topicsFail)
        {
            directory.Topics = CallOutcome<IReadOnlyList<TopicInfo>>.Failed(TraceId);
        }
        else
        {
            cards.Own = CallOutcome<IReadOnlyList<OwnCardsOfTopic>>.Failed(TraceId);
        }

        var page = Ask();

        Assert.Equal("Karten, die du selbst geschrieben hast, bleiben erhalten.", page.Find(".goal-delete-cards").TextContent.Trim());
        Assert.Empty(page.FindAll(".goal-delete legend"));

        Confirm(page);

        Assert.Equal([(Bio.Id, (bool?)null)], goals.Deleted);
    }

    [Fact]
    public async Task PressedTooEarly_AsksFirst()
    {
        Own((Cells, 2));
        cards.OwnGate = new TaskCompletionSource();
        var page = Ask();
        Assert.Equal(FeedbackTexts.MaterialList.LookingForOwnCards, page.Find(".goal-delete-cards").TextContent.Trim());

        var pressed = page.Find(".goal-delete-confirm").ClickAsync();
        cards.OwnGate.SetResult();
        await pressed;

        Assert.NotNull(page.Find(".goal-delete legend"));
        Assert.Empty(goals.Deleted);

        await page.Find(".goal-delete-confirm").ClickAsync();
        Assert.Equal([(Bio.Id, (bool?)false)], goals.Deleted);
    }

    [Fact]
    public async Task NobodyCountsTheCards_DeletesWithoutAChoice()
    {
        Services.AddSingleton(RetryTiming.Default with { OwnCardsWithin = TimeSpan.FromMilliseconds(50) });
        cards.OwnGate = new TaskCompletionSource();
        var page = Ask();

        await page.Find(".goal-delete-confirm").ClickAsync();

        Assert.Equal([(Bio.Id, (bool?)null)], goals.Deleted);
    }

    [Fact]
    public async Task ClosedWhileWaiting_DeletesNothing()
    {
        cards.OwnGate = new TaskCompletionSource();
        var page = Ask();
        var pressed = page.Find(".goal-delete-confirm").ClickAsync();

        await page.Find(".goal-delete-cancel").ClickAsync();
        await pressed;

        Assert.Empty(goals.Deleted);
        Assert.NotNull(page.Find(".goal-delete-open"));
    }

    [Fact]
    public async Task WhileItRuns_TheChoiceIsFixed_AndASecondPressCountsOnce()
    {
        Own((Cells, 2));
        goals.HoldDeletion = new TaskCompletionSource();
        var page = Ask();

        var pressed = page.Find(".goal-delete-confirm").ClickAsync();
        await page.Find(".goal-delete-confirm").ClickAsync();

        Assert.Equal(FeedbackTexts.MaterialList.Deleting, page.Find(".goal-delete-confirm").TextContent);
        Assert.Empty(page.FindAll(".goal-delete legend, .goal-delete-cancel"));
        Assert.Equal(FeedbackTexts.MaterialList.OwnCardsStay, page.Find(".goal-delete-choice").TextContent.Trim());
        goals.HoldDeletion.SetResult();
        await pressed;
        Assert.Single(goals.Deleted);
    }

    // AC2: unsaved entries of a goal that is gone are no question any more
    [Fact]
    public void Deleted_LeadsToTheGoals_WithoutAskingAboutChanges()
    {
        var page = Ask();
        page.Find("#goal-name").Input("Bio 2");

        Confirm(page);

        Assert.Equal(GoalList.DeletedHref, Navigation.ToBaseRelativePath(Navigation.Uri));
        Assert.True(Navigation.History.First().Options.ReplaceHistoryEntry);
        Assert.Empty(page.FindAll(".leave-question"));
    }

    [Fact]
    public void GoalWithItsExamOver_CanBeDeletedToo()
    {
        goals.Loads.Clear();
        goals.Loads.Enqueue(CallOutcome<LearningGoalInfo>.Ok(
            Bio with { Kind = LearningGoalValues.ExamPreparation, ExamType = "Klausur", ExamDate = new DateOnly(2020, 1, 1) }));

        Confirm(Ask());

        Assert.Equal([(Bio.Id, (bool?)null)], goals.Deleted);
    }

    // AC2: empty on both pages, even while the old material is still on its way out
    [Fact]
    public void LastGoalDeleted_LeavesTheEmptyState_InTheListAndOnHome()
    {
        Services.AddQuietAnswerSync();
        Services.AddSingleton<ITodayPlan>(new FakeTodayPlan().Answer(
            new TodayPlan(new DateOnly(2026, 12, 26), [], PlanEmpty.NoTopics, MasteryAvailable: true, [], [])));
        Services.AddSingleton<ILearningMaterial>(new FakeLearningMaterial()
            .Topics(new TopicInfo(Cells, "Zelle", [], LearningGoalId: Bio.Id))
            .Documents(new DocumentInfo(Guid.NewGuid(), "Skript", DocumentStatus.Analyzing, DateTimeOffset.UnixEpoch, LearningGoalId: Bio.Id)));
        goals.List(Bio);
        Confirm(Ask());

        var list = Render<GoalList>();
        Assert.Contains(FeedbackTexts.GoalList.Empty, list.Find(".empty-state").TextContent);
        Assert.DoesNotContain(Bio.Id.ToString(), list.Markup);

        var home = Render<TodayPlanView>();
        Assert.Contains(FeedbackTexts.Plan.NoGoal, home.Find(".empty-state").TextContent);
        Assert.Equal("lernziele/neu", home.Find(".state-actions a").GetAttribute("href"));
        Assert.DoesNotContain(Bio.Id.ToString(), home.Markup);
        Assert.DoesNotContain("Zelle", home.Markup);
        Assert.DoesNotContain("Skript", home.Markup);
    }

    // AC3
    [Theory]
    [InlineData("Zu viele Änderungen. Warte eine Minute.", "Zu viele Änderungen. Warte eine Minute.")]
    [InlineData(null, CallProblem.TooMany)]
    public void Limit_SaysWhy_AndASecondTryWorks(string? sentence, string shown)
    {
        goals.Deletions.Enqueue(new CallOutcome<bool>(CallResult.Limited, Messages: sentence is null ? [] : [sentence]));
        var page = Ask();

        Confirm(page);

        Assert.Contains(shown, page.Find(".goal-delete-problem").TextContent);
        AssertSecondTryWorks(page);
    }

    [Fact]
    public void StillThere_SaysSo_AndLetsTheUserChooseAgain()
    {
        Own((Cells, 2));
        goals.Deletions.Enqueue(CallOutcome<bool>.Failed(TraceId));
        var page = Ask();
        Choice(page, "delete").Change("delete");

        Confirm(page);

        var said = page.Find(".goal-delete-problem").TextContent;
        Assert.Contains("„Biologie“ ist noch da. Das Löschen hat nicht geklappt.", said);
        Assert.Contains(TraceId, said);
        Choice(page, "keep").Change("keep");
        AssertSecondTryWorks(page);
        Assert.Equal([true, false], goals.Deleted.Select(sent => sent.DeleteOwnCards));
    }

    // The first try may have stored its choice already
    [Theory]
    [InlineData("delete", "Deine Karten werden mitgelöscht.")]
    [InlineData("keep", "Deine Karten bleiben.")]
    public void NoClearAnswer_SaysSo_AndFixesTheChoice(string chosen, string text)
    {
        Own((Cells, 2));
        goals.Deletions.Enqueue(CallOutcome<bool>.Failed(TraceId));
        var page = Ask();
        goals.Loads.Clear();
        goals.Loads.Enqueue(CallOutcome<LearningGoalInfo>.Failed());
        Choice(page, chosen).Change(chosen);

        Confirm(page);

        Assert.Contains(FeedbackTexts.GoalDeletion.Unclear, page.Find(".goal-delete-problem").TextContent);
        Assert.Contains(TraceId, page.Find(".goal-delete-problem").TextContent);
        Assert.Empty(page.FindAll(".goal-delete legend"));
        Assert.Equal(text, page.Find(".goal-delete-choice").TextContent.Trim());
        AssertSecondTryWorks(page);
        Assert.All(goals.Deleted, sent => Assert.Equal(chosen == "delete", sent.DeleteOwnCards));
    }

    [Fact]
    public void AnswerLost_ButTheGoalIsGone_CountsAsDeleted()
    {
        goals.Deletions.Enqueue(CallOutcome<bool>.Failed(TraceId));
        var page = Ask();
        goals.Loads.Clear();

        Confirm(page);

        Assert.Equal(GoalList.DeletedHref, Navigation.ToBaseRelativePath(Navigation.Uri));
    }

    // The shell says the login ran out
    [Fact]
    public void SignedOut_KeepsTheWarning_AndLeadsNowhere()
    {
        goals.Deletions.Enqueue(CallOutcome<bool>.SignedOut);
        var page = Ask();

        Confirm(page);

        Assert.NotNull(page.Find(".goal-delete-warning"));
        Assert.Empty(page.Find(".goal-delete-problem").TextContent.Trim());
        Assert.EndsWith("/bearbeiten", Navigation.Uri);
    }

    private static LearningGoalInfo Goal(string name) =>
        new(Guid.NewGuid(), LearningGoalValues.FreeLearning, name, null, null, null, "de", null, DateTime.UnixEpoch);

    private void Own(params (Guid Topic, int Cards)[] topics) =>
        cards.Own = CallOutcome<IReadOnlyList<OwnCardsOfTopic>>.Ok([.. topics.Select(topic => new OwnCardsOfTopic(topic.Topic, topic.Cards))]);

    private IRenderedComponent<GoalEdit> Ask()
    {
        SetRendererInfo(new RendererInfo("WebAssembly", isInteractive: true));
        Navigation.NavigateTo(GoalEdit.PathOf(Bio.Id));
        var page = Render<GoalEdit>(parameters => parameters.Add(edit => edit.Id, Bio.Id));
        page.Find(".goal-delete-open").Click();
        return page;
    }

    private void AssertSecondTryWorks(IRenderedComponent<GoalEdit> page)
    {
        Assert.Equal(FeedbackTexts.Connection.Retry, page.Find(".goal-delete-confirm").TextContent);

        Confirm(page);

        Assert.Equal(2, goals.Deleted.Count);
        Assert.Equal(GoalList.DeletedHref, Navigation.ToBaseRelativePath(Navigation.Uri));
    }

    private static void Confirm(IRenderedComponent<GoalEdit> page) => page.Find(".goal-delete-confirm").Click();

    private static AngleSharp.Dom.IElement Choice(IRenderedComponent<GoalEdit> page, string value) =>
        page.Find($".goal-delete input[value={value}]");
}