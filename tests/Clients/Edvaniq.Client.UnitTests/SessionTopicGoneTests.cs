using Bunit;
using Bunit.TestDoubles;

using Edvaniq.Client.Core;
using Edvaniq.Client.UI.Feedback;
using Edvaniq.Client.UI.Pages;

using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Client.UnitTests;

// #402, #523: material or a goal gone during a session leads home with a hint, everything else goes its old way
public sealed class SessionTopicGoneTests : BunitContext
{
    private static readonly Guid Topic = Guid.Parse("5f0c4a3e-1b2d-4c5e-8f9a-0b1c2d3e4f50");
    private static readonly Guid Block = Guid.Parse("2e3f4a5b-6c7d-4e8f-9a0b-1c2d3e4f5a62");

    private static readonly SessionStep Unit = new(SessionStepKind.IntroductionUnit, Empty: false, null);
    private static readonly SessionStep Quiz = new(SessionStepKind.Quiz, Empty: false, 3);

    private static readonly CallOutcome<BlockQuiz> Gone = new(CallResult.NotFound);
    private static readonly CallOutcome<SessionInfo> Failed = CallOutcome<SessionInfo>.Failed();

    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

    private readonly FakeReturnSignal signal = new();
    private readonly FakeQuiz answers = new();

    private NavigationManager Navigation => Services.GetRequiredService<NavigationManager>();

    private string Home => $"{Navigation.BaseUri}{SessionEndedNote.Path}";

    public SessionTopicGoneTests()
    {
        Services.AddQuietAnswerSync();
        Services.AddSingleton<TimeProvider>(new ManualTime());
        Services.AddSingleton<IReturnSignal>(signal);
        Services.AddSingleton<ILearningMaterial>(new FakeLearningMaterial().Topics(new TopicInfo(Topic, "Photosynthese", [])));
        Services.AddSingleton<IQuiz>(answers);
        Services.AddSingleton<ISessionResults>(new FakeSessionResults().Round(CallOutcome<SessionReport>.Failed()));
        Services.AddSingleton(new SummaryPolling(Interval: TimeSpan.FromMilliseconds(10), Limit: TimeSpan.FromMilliseconds(60)));
        Services.AddSingleton<ITopicSummaries>(new FakeTopicSummaries().OnRequest(
            new TopicSummary(Topic, SummaryLength.Standard, SummaryStatus.Ready, "Standardtext.", null, true, [])));
        Services.AddSingleton(new RetryTiming(TimeSpan.FromMilliseconds(10), TimeSpan.FromMilliseconds(10), TimeSpan.Zero, TimeSpan.Zero)
        {
            RetryCap = TimeSpan.FromMilliseconds(20),
            GiveUpAfter = TimeSpan.FromMilliseconds(100),
            GoneFor = TimeSpan.FromMilliseconds(30),
        });
        JSInterop.Mode = JSRuntimeMode.Loose;
    }

    // Planning already ended it, whichever call hears of it first
    [Theory]
    [InlineData(CallResult.Rejected)]
    [InlineData(CallResult.NotFound)]
    public void NextStep_AfterTheRemoval_LeadsHome(CallResult result)
    {
        var sessions = Sessions(Unit, Quiz).Answer("advance", new(result));
        sessions.Answer("get", Ended(sessions, removed: true));
        Services.AddSingleton<ICheckQuestions>(new FakeCheckQuestions().Start(new CheckQuestions(Topic, false, [])));
        var view = RenderRunner(sessions, new FakeBlockQuiz());

        view.Find(".unit-actions button").Click();
        view.Find(".unit-no-checks button").Click();
        view.Find(".runner-go-on").Click();

        view.WaitForAssertion(() => Assert.Equal(Home, Navigation.Uri), Wait);
    }

    [Fact]
    public void Complete_AfterTheRemoval_LeadsHome()
    {
        var sessions = Sessions(Quiz);
        sessions.Answer("complete", Ended(sessions, removed: false)).Answer("get", Ended(sessions, removed: true));
        var view = RenderRunner(sessions, new FakeBlockQuiz().Open(QuizOf(answered: true)));

        view.Find(".runner-go-on").Click();

        view.WaitForAssertion(() => Assert.Equal(Home, Navigation.Uri), Wait);
    }

    [Fact]
    public void Return_AfterTheRemoval_LeadsHome()
    {
        var sessions = Sessions(Quiz);
        RenderRunner(sessions, new FakeBlockQuiz().Open(QuizOf()));
        sessions.Answer("get", Ended(sessions, removed: true));

        signal.Return();

        Assert.Equal(Home, Navigation.Uri);
    }

    // #523: the learning goal was deleted or completed, on this device or another one
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Return_AfterTheGoalEnded_LeadsHome(bool deleted)
    {
        var sessions = Sessions(Quiz);
        RenderRunner(sessions, new FakeBlockQuiz().Open(QuizOf()));
        sessions.Answer("get", GoalEnded(sessions, deleted));

        signal.Return();

        Assert.Equal(HomeOf(deleted), Navigation.Uri);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Complete_AfterTheGoalEnded_LeadsHome(bool deleted)
    {
        var sessions = Sessions(Quiz);
        sessions.Answer("complete", deleted ? new(CallResult.NotFound) : Ended(sessions, removed: false)).Answer("get", GoalEnded(sessions, deleted));
        var view = RenderRunner(sessions, new FakeBlockQuiz().Open(QuizOf(answered: true)));

        view.Find(".runner-go-on").Click();

        view.WaitForAssertion(() => Assert.Equal(HomeOf(deleted), Navigation.Uri), Wait);
    }

    [Fact]
    public void Abort_AfterTheGoalWasDeleted_LeadsHome()
    {
        var sessions = Sessions(Quiz).Answer("abort", new(CallResult.NotFound)).Answer("get", new(CallResult.NotFound));
        var view = RenderRunner(sessions, new FakeBlockQuiz().Open(QuizOf()));

        view.Find(".runner-abort-button").Click();
        view.Find(".runner-abort-confirm").Click();

        view.WaitForAssertion(() => Assert.Equal(HomeOf(deleted: true), Navigation.Uri), Wait);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void QuizGone_AfterTheGoalEnded_LeadsHome(bool deleted)
    {
        var sessions = Sessions(Quiz);
        sessions.Answer("get", GoalEnded(sessions, deleted));
        var view = RenderRunner(sessions, new FakeBlockQuiz().Open(Gone));

        view.WaitForAssertion(() => Assert.Equal(HomeOf(deleted), Navigation.Uri), Wait);
        Assert.DoesNotContain("abort", sessions.Calls);
    }

    // Nothing was open here, so nobody knows why the block is missing
    [Fact]
    public void AnUnknownAddress_GetsTheGeneralHint()
    {
        var view = RenderRunner(Sessions(Quiz).Answer("start", new(CallResult.NotFound)), new FakeBlockQuiz());

        Assert.Contains(FeedbackTexts.Runner.BlockGone, view.Markup, StringComparison.Ordinal);
        Assert.Equal(Navigation.BaseUri, Navigation.Uri);
    }

    // The question pool is gone first, Planning hears of it a moment later
    [Fact]
    public void QuizGone_WaitsForPlanning_ThenLeadsHome_WithoutBreakingOff()
    {
        var sessions = Sessions(Quiz);
        sessions.Answer("get", Running(sessions)).Answer("get", Ended(sessions, removed: true));
        var quizzes = new FakeBlockQuiz().Open(Gone);
        var view = RenderRunner(sessions, quizzes);

        view.WaitForAssertion(() => Assert.Equal(Home, Navigation.Uri), Wait);
        Assert.Equal(["get", "get"], sessions.Calls[1..]);
        Assert.Single(quizzes.Opened);
    }

    // Assessment didn't know a new topic yet: the second load goes through, nothing is broken off
    [Fact]
    public void QuizGone_LoadsTheSecondTime_GoesOn()
    {
        var sessions = Sessions(Quiz);
        var quizzes = new FakeBlockQuiz().Open(Gone).Open(QuizOf());
        var view = RenderRunner(sessions, quizzes);

        view.WaitForAssertion(() => Assert.Single(view.FindAll("#option-1")), Wait);
        Assert.Equal(2, quizzes.Opened.Count);
        Assert.DoesNotContain("abort", sessions.Calls);
        Assert.False(view.Find(".runner-content").HasAttribute("hidden"));
        Assert.Equal(Navigation.BaseUri, Navigation.Uri);
    }

    [Fact]
    public void QuizGoneTwice_StillRunning_BreaksOff_AndLeadsHome()
    {
        var sessions = Sessions(Quiz);
        var quizzes = new FakeBlockQuiz().Open(Gone);
        var view = RenderRunner(sessions, quizzes);

        view.WaitForAssertion(() => Assert.Equal(Home, Navigation.Uri), Wait);
        Assert.Equal(2, quizzes.Opened.Count);
        Assert.Equal("abort", sessions.Calls[^1]);
        Assert.Single(sessions.Calls, call => call == "abort");
    }

    [Fact]
    public void AnswerGone_AsksPlanning_ThenLeadsHome()
    {
        answers.Answer(new CallOutcome<GradedAnswer>(CallResult.NotFound));
        var sessions = Sessions(Quiz);
        sessions.Answer("get", Ended(sessions, removed: true));
        var view = RenderRunner(sessions, new FakeBlockQuiz().Open(QuizOf()));

        view.Find("#option-1").Change("1");
        view.Find("form").Submit();

        view.WaitForAssertion(() => Assert.Equal(Home, Navigation.Uri), Wait);
    }

    [Fact]
    public void UnitGone_AsksPlanning_ThenLeadsHome()
    {
        Services.AddSingleton<ICheckQuestions>(new FakeCheckQuestions().Start(new CallOutcome<CheckQuestions>(CallResult.NotFound)));
        var sessions = Sessions(Unit, Quiz);
        sessions.Answer("get", Ended(sessions, removed: true));
        var view = RenderRunner(sessions, new FakeBlockQuiz());

        view.Find(".unit-actions button").Click();

        view.WaitForAssertion(() => Assert.Equal(Home, Navigation.Uri), Wait);
    }

    // Only a 404 is a topic gone: no questions yet, a failure or a lost login break nothing off
    [Theory]
    [InlineData(CallResult.NotReady)]
    [InlineData(CallResult.Failed)]
    [InlineData(CallResult.SignedOut)]
    public async Task QuizNotLoaded_ForAnotherReason_AsksAndEndsNothing(CallResult result)
    {
        var sessions = Sessions(Quiz);
        RenderRunner(sessions, new FakeBlockQuiz().Open(new CallOutcome<BlockQuiz>(result)));

        await Task.Delay(100, Xunit.TestContext.Current.CancellationToken);

        Assert.Single(sessions.Calls);
        Assert.Equal(Navigation.BaseUri, Navigation.Uri);
    }

    // Planning can't be asked: nothing is broken off, the content says what it knows
    [Theory]
    [InlineData(CallResult.Failed)]
    [InlineData(CallResult.SignedOut)]
    public async Task QuizGone_PlanningNotReached_BreaksNothingOff(CallResult result)
    {
        var sessions = Sessions(Quiz).Answer("get", new(result));
        var quizzes = new FakeBlockQuiz().Open(Gone);
        var view = RenderRunner(sessions, quizzes);

        view.WaitForAssertion(() => Assert.False(view.Find(".runner-content").HasAttribute("hidden")), Wait);
        await Task.Delay(100, Xunit.TestContext.Current.CancellationToken);

        Assert.Equal(["get"], sessions.Calls[1..]);
        Assert.Single(quizzes.Opened);
        Assert.Contains(FeedbackTexts.Quiz.TopicGone, view.Markup, StringComparison.Ordinal);
        Assert.Equal(Navigation.BaseUri, Navigation.Uri);
    }

    // A failed break-off is asked again like any other, then it leads home
    [Fact]
    public void QuizGoneTwice_BreakingOffFails_AsksAgain()
    {
        var sessions = Sessions(Quiz).Answer("abort", Failed);
        var view = RenderRunner(sessions, new FakeBlockQuiz().Open(Gone));

        view.WaitForAssertion(() => Assert.Equal(Home, Navigation.Uri), Wait);
        Assert.Equal(["abort", "abort"], sessions.Calls[^2..]);
    }

    // Ended on another device, or nobody can say why: the hint from before
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Ended_ForAnotherReason_SaysSoAsBefore(bool known)
    {
        var sessions = Sessions(Quiz).Answer("complete", new(CallResult.Rejected));
        sessions.Answer("get", known ? Ended(sessions, removed: false) : Failed);
        var view = RenderRunner(sessions, new FakeBlockQuiz().Open(QuizOf(answered: true)));

        view.Find(".runner-go-on").Click();

        view.WaitForAssertion(() => Assert.Equal(FeedbackTexts.Runner.EndedElsewhere, view.Find(".runner-ended-elsewhere").TextContent), Wait);
        Assert.Equal(Navigation.BaseUri, Navigation.Uri);
    }

    [Fact]
    public void Bonus_AsksWithoutABlock_AndEndsWithTheSameSentence()
    {
        var sessions = new FakeSessions(FakeSessions.Of(Quiz) with { Bonus = true });
        Services.AddSingleton<ISessions>(sessions);
        Services.AddSingleton<IBlockQuiz>(new FakeBlockQuiz().Open(QuizOf()));
        var view = Render<SessionRunnerView>(parameters => parameters.Add(p => p.Bonus, true));

        view.Find(".runner-abort-button").Click();
        Assert.Equal(FeedbackTexts.Runner.BonusAbortHint, view.Find(".runner-confirm p").TextContent);
        view.Find(".runner-abort-confirm").Click();

        Assert.Equal(FeedbackTexts.For(SessionResult.Cancelled).Title, view.Find(".session-result-title").TextContent);
        Assert.Equal(FeedbackTexts.Runner.BonusAbortHint, view.Find(".session-result-body").TextContent);
    }

    [Theory]
    [InlineData(SessionEndedNote.Path, "thema", FeedbackTexts.Runner.TopicGoneHint)]
    [InlineData(SessionEndedNote.GoalDeletedPath, "ziel-geloescht", FeedbackTexts.Runner.GoalDeletedHint)]
    [InlineData(SessionEndedNote.GoalCompletedPath, "ziel-beendet", FeedbackTexts.Runner.GoalCompletedHint)]
    public void Home_ShowsTheHint_AndCleansTheAddress(string path, string reason, string hint)
    {
        Navigation.NavigateTo(path);
        Assert.EndsWith($"={reason}", Navigation.Uri, StringComparison.Ordinal);

        var note = Render<SessionEndedNote>(parameters => parameters.Add(p => p.Reason, reason));

        Assert.Contains(FeedbackTexts.Runner.EndedFromOutside, note.Find("[role=status]").TextContent, StringComparison.Ordinal);
        Assert.Contains(hint, note.Find("[role=status]").TextContent, StringComparison.Ordinal);
        Assert.Equal(Navigation.BaseUri, Navigation.Uri);

        note.Render(parameters => parameters.Add(p => p.Reason, null));
        Assert.Single(note.FindAll(".session-ended-note"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Thema")]
    [InlineData("<b>Gewonnen</b>")]
    public void Home_AnyOtherValue_ShowsNothing(string? reason)
    {
        var note = Render<SessionEndedNote>(parameters => parameters.Add(p => p.Reason, reason));

        Assert.Equal("", note.Find("[role=status]").TextContent.Trim());
    }

    private static FakeSessions Sessions(params SessionStep[] steps) => new(FakeSessions.Of(steps));

    private static CallOutcome<SessionInfo> Running(FakeSessions sessions) => CallOutcome<SessionInfo>.Ok(sessions.Session);

    private static CallOutcome<SessionInfo> Ended(FakeSessions sessions, bool removed) =>
        CallOutcome<SessionInfo>.Ok(sessions.Session with { Outcome = SessionOutcome.Aborted, TopicRemoved = removed });

    private static CallOutcome<SessionInfo> GoalEnded(FakeSessions sessions, bool deleted) => deleted
        ? new(CallResult.NotFound)
        : CallOutcome<SessionInfo>.Ok(sessions.Session with { Outcome = SessionOutcome.Aborted, GoalCompleted = true });

    private string HomeOf(bool deleted) =>
        $"{Navigation.BaseUri}{(deleted ? SessionEndedNote.GoalDeletedPath : SessionEndedNote.GoalCompletedPath)}";

    private static BlockQuiz QuizOf(bool answered = false) => new(
        Guid.NewGuid(),
        Block,
        Topic,
        [new BlockQuizQuestion(Guid.NewGuid(), Topic, Guid.NewGuid(), "Wo findet die Lichtreaktion statt?", ["Im Zellkern", "In den Thylakoiden"], 1,
            answered, answered ? true : null, QuestionTypes.SingleChoice)],
        false);

    private IRenderedComponent<SessionRunnerView> RenderRunner(FakeSessions sessions, FakeBlockQuiz quizzes)
    {
        Services.AddSingleton<ISessions>(sessions);
        Services.AddSingleton<IBlockQuiz>(quizzes);
        return Render<SessionRunnerView>(parameters => parameters.Add(p => p.BlockId, Block));
    }
}