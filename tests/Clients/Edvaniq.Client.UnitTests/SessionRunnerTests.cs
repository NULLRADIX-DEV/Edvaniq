using Bunit;

using Edvaniq.Client.Core;
using Edvaniq.Client.UI.Feedback;
using Edvaniq.Client.UI.Pages;

using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Client.UnitTests;

// #396: a block's session step by step, empty review left out, breaking off asks first
public sealed class SessionRunnerTests : BunitContext
{
    private static readonly Guid Topic = Guid.Parse("5f0c4a3e-1b2d-4c5e-8f9a-0b1c2d3e4f50");
    private static readonly Guid Block = Guid.Parse("2e3f4a5b-6c7d-4e8f-9a0b-1c2d3e4f5a62");
    private static readonly Guid First = Guid.Parse("0b6f7a1e-6a5d-4a8e-9a11-2b9f1c3d4e01");

    private static readonly SessionStep Review = new(SessionStepKind.Review, Empty: true, null);
    private static readonly SessionStep Unit = new(SessionStepKind.IntroductionUnit, Empty: false, null);

    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

    private static readonly string[] NewTopicSteps = ["Neues Thema", "Quiz", "Abschluss"];

    private static string StartCall => $"start {Block:D}";

    public SessionRunnerTests()
    {
        Services.AddQuietAnswerSync();
        Services.AddSingleton<TimeProvider>(new ManualTime());

        // only #397's tests ask again by themselves
        Services.AddSingleton(new RetryTiming(TimeSpan.FromHours(1), TimeSpan.FromHours(1), TimeSpan.Zero, TimeSpan.FromHours(1)));
        Services.AddSingleton<ILearningMaterial>(new FakeLearningMaterial().Topics(new TopicInfo(Topic, "Photosynthese", [])));
        Services.AddSingleton(new SummaryPolling(Interval: TimeSpan.FromMilliseconds(10), Limit: TimeSpan.FromMilliseconds(60)));
        Services.AddSingleton<ITopicSummaries>(new FakeTopicSummaries().OnRequest(
            new TopicSummary(Topic, SummaryLength.Standard, SummaryStatus.Ready, "Standardtext.", null, true, [])));
        Services.AddSingleton<IQuiz>(new FakeQuiz().Answer(new GradedAnswer(First, 1, true, 1, "Thylakoide.", 1000)));
        Services.AddSingleton<ISessionResults>(new FakeSessionResults().Round(CallOutcome<SessionReport>.Ok(Report())));
        JSInterop.Mode = JSRuntimeMode.Loose;
    }

    // AC: a new topic block skips the empty review, then unit, sized quiz and result, focus follows
    [Fact]
    public void NewTopic_LeavesOutTheReview_ThenUnitQuizAndResult()
    {
        var sessions = new FakeSessions(FakeSessions.Of(Review, Unit, Quiz(3)));
        var quizzes = new FakeBlockQuiz().Open(QuizOf(answered: false));
        var view = RenderRunner(sessions, quizzes);

        Assert.Equal([StartCall, "advance 1"], sessions.Calls);
        AssertProgress(view, "Schritt 1 von 3: Neues Thema", NewTopicSteps, current: 0);
        Assert.Empty(view.FindAll(".runner-unknown"));
        Assert.Empty(quizzes.Opened);
        Assert.Empty(Focused());

        view.Find(".unit-actions button").Click();
        view.Find(".unit-no-checks button").Click();
        var toQuiz = view.Find(".unit-done ~ .runner-way .runner-go-on");
        Assert.Equal(FeedbackTexts.Runner.ToQuiz, toQuiz.TextContent);
        toQuiz.Click();

        Assert.Equal([StartCall, "advance 1", "advance 2"], sessions.Calls);
        AssertProgress(view, "Schritt 2 von 3: Quiz", NewTopicSteps, current: 1);
        Assert.Equal([(Topic, Block, 3)], quizzes.Opened);
        Assert.Empty(view.FindAll(".unit-step"));
        Assert.Equal(ReferenceId(view.Find("#runner-heading")), Focused()[^1]);

        view.Find("#option-1").Change("1");
        view.Find("form").Submit();
        view.Find(".quiz-feedback ~ .quiz-actions button").Click();
        var complete = view.Find(".block-quiz-done ~ .runner-way .runner-go-on");
        Assert.Equal(FeedbackTexts.Runner.Complete, complete.TextContent);
        complete.Click();

        Assert.Equal([StartCall, "advance 1", "advance 2", "complete"], sessions.Calls);
        AssertProgress(view, "Schritt 3 von 3: Abschluss", NewTopicSteps, current: 2);
        Assert.Equal(FeedbackTexts.For(SessionResult.Mixed).Title, view.Find(".session-result-title").TextContent);
        Assert.Equal("3 von 5 Fragen richtig, 2 diesmal nicht richtig", view.Find(".session-result-counts").TextContent);
        Assert.Empty(view.FindAll(".runner-abort-button"));
        Assert.Equal("", view.Find(".runner-home").GetAttribute("href"));
        Assert.Equal(ReferenceId(view.Find("#runner-heading")), Focused()[^1]);
    }

    // AC: a review block or an introduced topic goes straight to the quiz, default size if none
    [Fact]
    public void WithoutUnit_GoesStraightIntoTheQuiz()
    {
        var sessions = new FakeSessions(FakeSessions.Of(Review, Quiz(null)));
        var quizzes = new FakeBlockQuiz().Open(QuizOf(answered: false));
        var view = RenderRunner(sessions, quizzes);

        Assert.Equal([StartCall, "advance 1"], sessions.Calls);
        AssertProgress(view, "Schritt 1 von 2: Quiz", ["Quiz", "Abschluss"], current: 0);
        Assert.Equal([(Topic, Block, BlockQuizView.DefaultSize)], quizzes.Opened);
        Assert.Empty(view.FindAll(".unit-step"));
    }

    // #1267: asked for 15, the topic has fewer, the block still gets done
    [Fact]
    public void FewerQuestionsThanAskedFor_StillCompletesTheBlock()
    {
        var sessions = new FakeSessions(FakeSessions.Of(Review, Quiz(15)));
        var quizzes = new FakeBlockQuiz().Open(QuizOf(answered: false));
        var view = RenderRunner(sessions, quizzes);
        Assert.Equal([(Topic, Block, 15)], quizzes.Opened);

        view.Find("#option-1").Change("1");
        view.Find("form").Submit();
        view.Find(".quiz-feedback ~ .quiz-actions button").Click();
        view.Find(".block-quiz-done ~ .runner-way .runner-go-on").Click();

        Assert.Equal([StartCall, "advance 1", "complete"], sessions.Calls);
        Assert.NotEmpty(view.FindAll(".session-result-title"));
    }

    // all questions reported before the quiz was made
    [Fact]
    public void NoQuestionsLeft_SaysSo_AndTheSessionStillEnds()
    {
        Services.AddSingleton<ISessionResults>(new FakeSessionResults().Round(CallOutcome<SessionReport>.Ok(
            Report() with { Answered = 0, Correct = 0, Wrong = 0, Cards = 0 })));
        var sessions = new FakeSessions(FakeSessions.Of(Review, Unit, Quiz(3)));
        var quizzes = new FakeBlockQuiz().Open(new CallOutcome<BlockQuiz>(CallResult.NotReady));
        var view = RenderRunner(sessions, quizzes);
        view.Find(".unit-actions button").Click();
        view.Find(".unit-no-checks button").Click();
        view.Find(".runner-go-on").Click();

        AssertProgress(view, "Schritt 2 von 3: Quiz", NewTopicSteps, current: 1);
        Assert.Contains("Zu diesem Thema gibt es gerade keine weiteren Fragen.", view.Find(".quiz-status[role=status]").TextContent, StringComparison.Ordinal);
        Assert.Equal(ReferenceId(view.Find("#runner-heading")), Focused()[^1]);
        Assert.Empty(view.FindAll(".runner-content .state-actions"));
        var complete = view.Find(".runner-content .runner-go-on");
        Assert.Equal(FeedbackTexts.Runner.Complete, complete.TextContent);
        complete.Click();

        Assert.Equal([StartCall, "advance 1", "advance 2", "complete"], sessions.Calls);
        AssertProgress(view, "Schritt 3 von 3: Abschluss", NewTopicSteps, current: 2);
        Assert.Equal(FeedbackTexts.For(SessionResult.NoQuestions).Title, view.Find(".session-result-title").TextContent);
        Assert.Contains(FeedbackTexts.SessionReport.Ready, view.Find(".session-result-status").TextContent, StringComparison.Ordinal);
        Assert.Empty(view.FindAll(".session-result-counts"));
        Assert.Equal(ReferenceId(view.Find("#runner-heading")), Focused()[^1]);
    }

    // AC: a session already running for the block goes on at the step Planning kept, without moving it.
    [Fact]
    public void Existing_GoesOnAtTheKeptStep()
    {
        var sessions = new FakeSessions(FakeSessions.Of(Review, Unit, Quiz(3)) with { Existing = true, CurrentStep = 2 });
        var quizzes = new FakeBlockQuiz().Open(QuizOf(answered: false));
        var view = RenderRunner(sessions, quizzes);

        Assert.Equal([StartCall], sessions.Calls);
        AssertProgress(view, "Schritt 2 von 3: Quiz", NewTopicSteps, current: 1);
        Assert.Equal([(Topic, Block, 3)], quizzes.Opened);
    }

    // While the empty review is left out, nothing of it shows: the start is still under way.
    [Fact]
    public void LeavingOutTheReview_ShowsTheStart_NotTheStep()
    {
        var gate = new TaskCompletionSource();
        var sessions = new FakeSessions(FakeSessions.Of(Review, Quiz(3))) { Gate = gate, GatedCall = "advance" };
        var view = RenderRunner(sessions, new FakeBlockQuiz().Open(QuizOf(answered: false)));

        Assert.Equal([StartCall, "advance 1"], sessions.Calls);
        Assert.Contains(FeedbackTexts.Runner.Starting, view.Find("[role=status]").TextContent, StringComparison.Ordinal);
        Assert.Empty(view.FindAll("#runner-heading"));
        Assert.Empty(view.FindAll(".runner-steps"));
        Assert.Empty(view.FindAll(".runner-unknown"));
        Assert.Empty(view.FindAll(".runner-abort-button"));

        gate.SetResult();
        view.WaitForAssertion(() => Assert.Equal("Schritt 1 von 2: Quiz", view.Find("#runner-heading").TextContent), Wait);
    }

    // A failure while leaving out the review is a failed start, with a retry and the way home.
    [Fact]
    public void LeavingOutTheReview_Failed_IsAFailedStart_WithRetry()
    {
        var sessions = new FakeSessions(FakeSessions.Of(Review, Quiz(3)))
            .Answer("advance", CallOutcome<SessionInfo>.Failed("4bf92f3577b34da6a3ce929d0e0e4736"));
        var view = RenderRunner(sessions, new FakeBlockQuiz().Open(QuizOf(answered: false)));

        Assert.Contains(FeedbackTexts.Runner.StartFailed, view.Find("[role=status]").TextContent, StringComparison.Ordinal);
        Assert.Empty(view.FindAll("#runner-heading"));
        Assert.Empty(view.FindAll(".runner-unknown"));
        Assert.Equal("", view.Find(".state-actions .runner-home").GetAttribute("href"));

        view.Find(".state-actions button").Click();

        Assert.Equal([StartCall, "advance 1", "advance 1"], sessions.Calls);
        AssertProgress(view, "Schritt 1 von 2: Quiz", ["Quiz", "Abschluss"], current: 0);
        Assert.Equal(ReferenceId(view.Find("#runner-heading")), Focused()[^1]);
    }

    // #405: the heading gets the focus once, not again when the mastery comes
    [Fact]
    public void Done_FocusesTheHeadingOnce_NotWhenTheMasteryComes()
    {
        var gate = new TaskCompletionSource();
        Services.AddSingleton<ISessionResults>(new FakeSessionResults { Gate = gate }
            .Round(CallOutcome<SessionReport>.Ok(Report()), Report() with { Complete = false, Topics = null }));
        var sessions = new FakeSessions(FakeSessions.Of(Review, Unit, Quiz(3)) with { Existing = true, CurrentStep = 2 });
        var view = RenderRunner(sessions, new FakeBlockQuiz().Open(QuizOf(answered: false)));

        view.Find(".runner-abort-button").Click();
        view.Find(".runner-abort-confirm").Click();
        var focused = Focused();
        Assert.Equal(ReferenceId(view.Find("#runner-heading")), focused[^1]);

        gate.SetResult();

        view.WaitForAssertion(() => Assert.Single(view.FindAll(".session-result-topic")));
        Assert.Equal(focused, Focused());
    }

    // AC: breaking off asks in the page first, yes ends the session once and shows what was answered
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void Abort_AsksFirst_ThenEndsTheSession_AndShowsWhatWasAnswered(int at)
    {
        var sessions = new FakeSessions(FakeSessions.Of(Review, Unit, Quiz(3)) with { Existing = true, CurrentStep = at });
        var view = RenderRunner(sessions, new FakeBlockQuiz().Open(QuizOf(answered: false)));

        view.Find(".runner-abort-button").Click();

        Assert.Equal(FeedbackTexts.Runner.AbortQuestion, view.Find("#runner-confirm-heading").TextContent);
        Assert.Equal(ReferenceId(view.Find("#runner-confirm-heading")), Focused()[^1]);
        Assert.Empty(view.FindAll(".runner-abort-button"));
        Assert.Equal([StartCall], sessions.Calls);

        view.Find(".runner-abort-confirm").Click();

        Assert.Equal([StartCall, "abort"], sessions.Calls);
        AssertProgress(view, "Schritt 3 von 3: Abschluss", NewTopicSteps, current: 2);
        Assert.Equal(FeedbackTexts.For(SessionResult.Cancelled).Title, view.Find(".session-result-title").TextContent);
        Assert.Equal("3 von 5 Fragen richtig, 2 diesmal nicht richtig", view.Find(".session-result-counts").TextContent);
        Assert.Empty(view.FindAll(".runner-confirm"));
        Assert.Empty(view.FindAll(".runner-abort-button"));
        Assert.Equal(ReferenceId(view.Find("#runner-heading")), Focused()[^1]);
    }

    // AC: Weiterlernen or Escape leaves everything as it was and takes the focus back to the button
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void KeepLearning_LeavesEverythingAsItWas(bool escape)
    {
        var sessions = new FakeSessions(FakeSessions.Of(Review, Unit, Quiz(3)) with { Existing = true, CurrentStep = 1 });
        var view = RenderRunner(sessions);
        view.Find(".unit-actions button").Click();
        var before = view.Find(".unit-step").TextContent;

        view.Find(".runner-abort-button").Click();
        if (escape)
        {
            view.Find(".runner-confirm").KeyDown(new KeyboardEventArgs { Key = "Escape" });
        }
        else
        {
            view.Find(".runner-keep").Click();
        }

        Assert.Empty(view.FindAll(".runner-confirm"));
        Assert.Equal(ReferenceId(view.Find(".runner-abort-button")), Focused()[^1]);
        Assert.Equal([StartCall], sessions.Calls);
        Assert.Equal(before, view.Find(".unit-step").TextContent);
        AssertProgress(view, "Schritt 1 von 3: Neues Thema", NewTopicSteps, current: 0);
    }

    // AC: a second click while the first is on its way sends nothing, for ending and for breaking off.
    [Theory]
    [InlineData("complete")]
    [InlineData("abort")]
    public void SecondClick_SendsNothing(string call)
    {
        var sessions = new FakeSessions(FakeSessions.Of(Review, Quiz(3)) with { Existing = true, CurrentStep = 1 });
        var view = RenderRunner(sessions, new FakeBlockQuiz().Open(QuizOf(answered: true)));
        var gate = new TaskCompletionSource();
        if (call == "abort")
        {
            view.Find(".runner-abort-button").Click();
        }

        sessions.Gate = gate;
        var button = view.Find(call == "abort" ? ".runner-abort-confirm" : ".runner-go-on");
        button.Click();
        button.Click();

        Assert.Contains(FeedbackTexts.Runner.Saving, view.Find("[role=status]").TextContent, StringComparison.Ordinal);
        gate.SetResult();
        view.WaitForAssertion(() => Assert.Equal("Schritt 2 von 2: Abschluss", view.Find("#runner-heading").TextContent), Wait);
        Assert.Equal([StartCall, call], sessions.Calls);
    }

    // AC: a block gone from the plan or done already is a hint with the way home, no error page
    [Theory]
    [InlineData(CallResult.NotFound, FeedbackTexts.Runner.BlockGone, FeedbackTexts.Runner.BlockGoneHint)]
    [InlineData(CallResult.Rejected, FeedbackTexts.Runner.BlockDone, FeedbackTexts.Runner.BlockDoneHint)]
    public void StartRefused_IsAHint_WithTheWayHome(CallResult result, string title, string hint)
    {
        var sessions = new FakeSessions(FakeSessions.Of(Review, Quiz(3)))
            .Answer("start", new CallOutcome<SessionInfo>(result, Messages: ["Planning's sentence."]));
        var view = RenderRunner(sessions);

        var status = view.Find("[role=status]").TextContent;
        Assert.Contains(title, status, StringComparison.Ordinal);
        Assert.Contains(hint, status, StringComparison.Ordinal);
        Assert.Equal("", view.Find(".runner-home").GetAttribute("href"));
        Assert.Empty(view.FindAll(".runner-steps"));
        Assert.Equal([StartCall], sessions.Calls);
    }

    // A failed start offers the same start again and the way home
    [Fact]
    public void StartFailed_OffersARetry()
    {
        var sessions = new FakeSessions(FakeSessions.Of(Review, Quiz(3)) with { Existing = true, CurrentStep = 1 })
            .Answer("start", CallOutcome<SessionInfo>.Failed("4bf92f3577b34da6a3ce929d0e0e4736"));
        var view = RenderRunner(sessions, new FakeBlockQuiz().Open(QuizOf(answered: false)));

        Assert.Contains(FeedbackTexts.Runner.StartFailed, view.Find("[role=status]").TextContent, StringComparison.Ordinal);
        Assert.Contains("4bf92f3577b34da6a3ce929d0e0e4736", view.Markup, StringComparison.Ordinal);
        Assert.Equal("", view.Find(".state-actions .runner-home").GetAttribute("href"));

        view.Find(".state-actions button").Click();

        Assert.Equal([StartCall, StartCall], sessions.Calls);
        AssertProgress(view, "Schritt 1 von 2: Quiz", ["Quiz", "Abschluss"], current: 0);
    }

    // #409: a bonus review starts without a block and runs its quiz on Planning's block
    [Fact]
    public void Bonus_StartsWithoutABlock_AndRunsTheQuiz()
    {
        var sessions = new FakeSessions(FakeSessions.Of(Review, Quiz(5)) with { Bonus = true });
        var quizzes = new FakeBlockQuiz().Open(QuizOf(answered: false));
        var view = RenderBonus(sessions, quizzes);

        Assert.Equal(["bonus", "advance 1"], sessions.Calls);
        AssertProgress(view, "Schritt 1 von 2: Quiz", ["Quiz", "Abschluss"], current: 0);
        Assert.Equal([(Topic, Block, 5)], quizzes.Opened);
    }

    // #409: no practised topic is a hint with the way home
    [Fact]
    public void Bonus_WithoutATopic_IsAHint_WithTheWayHome()
    {
        var sessions = new FakeSessions(FakeSessions.Of(Review, Quiz(3)))
            .Answer("bonus", new CallOutcome<SessionInfo>(CallResult.Rejected, Messages: ["Planning's sentence."]));
        var view = RenderBonus(sessions);

        var status = view.Find("[role=status]").TextContent;
        Assert.Contains(FeedbackTexts.Runner.NoBonusTopic, status, StringComparison.Ordinal);
        Assert.Contains(FeedbackTexts.Runner.NoBonusTopicHint, status, StringComparison.Ordinal);
        Assert.DoesNotContain(FeedbackTexts.Runner.BlockDone, status, StringComparison.Ordinal);
        Assert.Equal("", view.Find(".runner-home").GetAttribute("href"));
        Assert.Equal(["bonus"], sessions.Calls);
    }

    // #409: LearningEngine away or a rate limit, the retry starts the bonus again
    [Fact]
    public void Bonus_StartFailed_OffersARetry()
    {
        var sessions = new FakeSessions(FakeSessions.Of(Quiz(3)) with { Bonus = true })
            .Answer("bonus", CallOutcome<SessionInfo>.Failed());
        var view = RenderBonus(sessions);

        Assert.Contains(FeedbackTexts.Runner.StartFailed, view.Find("[role=status]").TextContent, StringComparison.Ordinal);

        view.Find(".state-actions button").Click();

        Assert.Equal(["bonus", "bonus"], sessions.Calls);
        AssertProgress(view, "Schritt 1 von 2: Quiz", ["Quiz", "Abschluss"], current: 0);
    }

    // AC: Planning saying the session has ended is a hint with the way home, no error page.
    [Fact]
    public void Ended_OnAStep_IsAHint_WithTheWayHome()
    {
        var sessions = new FakeSessions(FakeSessions.Of(Review, Unit, Quiz(3)) with { Existing = true, CurrentStep = 1 })
            .Answer("advance", new CallOutcome<SessionInfo>(CallResult.Rejected, Messages: ["Diese Session ist schon beendet."]));
        var view = RenderRunner(sessions);
        view.Find(".unit-actions button").Click();
        view.Find(".unit-no-checks button").Click();

        view.Find(".runner-go-on").Click();

        Assert.Equal(FeedbackTexts.Runner.Ended, view.Find("#runner-heading").TextContent);
        Assert.Equal(FeedbackTexts.Runner.EndedHint, view.Find(".runner-ended").TextContent);
        Assert.Equal("", view.Find(".runner-home").GetAttribute("href"));
        Assert.Empty(view.FindAll(".runner-steps"));
        Assert.Empty(view.FindAll(".runner-abort-button"));
        Assert.Equal(ReferenceId(view.Find("#runner-heading")), Focused()[^1]);
    }

    // A failed step stays and offers the same call again
    [Fact]
    public void StepFailed_KeepsTheStep_AndOffersARetry()
    {
        var sessions = new FakeSessions(FakeSessions.Of(Review, Quiz(3)) with { Existing = true, CurrentStep = 1 })
            .Answer("complete", CallOutcome<SessionInfo>.Failed("4bf92f3577b34da6a3ce929d0e0e4736"));
        var view = RenderRunner(sessions, new FakeBlockQuiz().Open(QuizOf(answered: true)));

        view.Find(".runner-go-on").Click();

        Assert.Contains(FeedbackTexts.Runner.CompleteFailed, view.Find("[role=status]").TextContent, StringComparison.Ordinal);
        AssertProgress(view, "Schritt 1 von 2: Quiz", ["Quiz", "Abschluss"], current: 0);
        Assert.Single(view.FindAll(".block-quiz-done"));

        view.Find(".state-actions button").Click();

        Assert.Equal([StartCall, "complete", "complete"], sessions.Calls);
        AssertProgress(view, "Schritt 2 von 2: Abschluss", ["Quiz", "Abschluss"], current: 1);
        Assert.Empty(view.FindAll(".state-actions"));
    }

    // A step this client doesn't know yet says so, and the way on stays.
    [Fact]
    public void UnknownStep_SaysSo_AndTheWayOnStays()
    {
        var sessions = new FakeSessions(FakeSessions.Of(Review, new SessionStep(null, false, null), Quiz(3)) with { Existing = true, CurrentStep = 1 });
        var view = RenderRunner(sessions);

        AssertProgress(view, "Schritt 1 von 3: Weiterer Schritt", ["Weiterer Schritt", "Quiz", "Abschluss"], current: 0);
        Assert.Contains(FeedbackTexts.Runner.UnknownStep, view.Find(".runner-unknown").TextContent, StringComparison.Ordinal);
        Assert.Equal(FeedbackTexts.Runner.ToQuiz, view.Find(".runner-go-on").TextContent);

        view.Find(".runner-go-on").Click();

        Assert.Equal([StartCall, "advance 2"], sessions.Calls);
    }

    private IRenderedComponent<SessionRunnerView> RenderRunner(FakeSessions sessions, FakeBlockQuiz? quizzes = null)
    {
        Services.AddSingleton<ISessions>(sessions);
        Services.AddSingleton<IBlockQuiz>(quizzes ?? new FakeBlockQuiz().Open(QuizOf(answered: false)));
        Services.AddSingleton<ICheckQuestions>(new FakeCheckQuestions().Start(new CheckQuestions(Topic, false, [])));
        return Render<SessionRunnerView>(parameters => parameters.Add(p => p.BlockId, Block));
    }

    private IRenderedComponent<SessionRunnerView> RenderBonus(FakeSessions sessions, FakeBlockQuiz? quizzes = null)
    {
        Services.AddSingleton<ISessions>(sessions);
        Services.AddSingleton<IBlockQuiz>(quizzes ?? new FakeBlockQuiz().Open(QuizOf(answered: false)));
        Services.AddSingleton<ICheckQuestions>(new FakeCheckQuestions().Start(new CheckQuestions(Topic, false, [])));
        return Render<SessionRunnerView>(parameters => parameters.Add(p => p.Bonus, true));
    }

    private static SessionStep Quiz(int? questions) => new(SessionStepKind.Quiz, Empty: false, questions);

    private static BlockQuiz QuizOf(bool answered) => new(
        Guid.NewGuid(),
        Block,
        Topic,
        [new BlockQuizQuestion(First, Topic, Guid.NewGuid(), "Wo findet die Lichtreaktion statt?", ["Im Zellkern", "In den Thylakoiden"], 1,
            answered, answered ? true : null, QuestionTypes.SingleChoice)],
        false);

    private static SessionReport Report() => new(
        Guid.Parse("3a4b5c6d-7e8f-4a9b-8c0d-1e2f3a4b5c63"),
        Completed: true,
        Answered: 5,
        Correct: 3,
        Wrong: 2,
        Complete: true,
        MasteryAvailable: true,
        Topics: [new MasteryChange(Topic, new(50, "new"), new(62, "building"))],
        DailyGoal: DailyGoalState.Open,
        Next: new NextBlock(Guid.NewGuid(), Topic, BlockKind.Learn, 15),
        TopicRemoved: false);

    private static void AssertProgress(IRenderedComponent<SessionRunnerView> view, string heading, string[] steps, int current)
    {
        Assert.Equal(heading, view.Find("#runner-heading").TextContent);
        Assert.Equal("-1", view.Find("#runner-heading").GetAttribute("tabindex"));
        var items = view.FindAll(".runner-steps li");
        Assert.Equal(steps, items.Select(item => item.TextContent));
        Assert.Equal(
            [.. steps.Select((_, index) => index == current ? "step" : null)],
            items.Select(item => item.GetAttribute("aria-current")));
    }

    private List<string> Focused() =>
        [.. JSInterop.Invocations
            .Where(invocation => invocation.Identifier.EndsWith("focus", StringComparison.Ordinal))
            .Select(invocation => Assert.IsType<ElementReference>(invocation.Arguments[0]).Id)];

    private static string ReferenceId(AngleSharp.Dom.IElement element)
    {
        var id = element.Attributes
            .Single(attribute => attribute.Name.Equals("blazor:elementReference", StringComparison.OrdinalIgnoreCase)).Value;
        Assert.NotEmpty(id);
        return id;
    }
}