using Bunit;

using Edvaniq.Client.Core;
using Edvaniq.Client.UI.Feedback;
using Edvaniq.Client.UI.Pages;
using Edvaniq.Client.UI.Shell;

using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Client.UnitTests;

// #398: after a login lost mid-session it goes on at the open question, each answer counts once
public sealed class SessionLoginTests : BunitContext
{
    private static readonly Guid Topic = Guid.Parse("5f0c4a3e-1b2d-4c5e-8f9a-0b1c2d3e4f50");
    private static readonly Guid Block = Guid.Parse("2e3f4a5b-6c7d-4e8f-9a0b-1c2d3e4f5a62");
    private static readonly Guid First = Guid.Parse("4c5d6e7f-8a9b-4c0d-8e1f-2a3b4c5d6e01");
    private static readonly Guid Second = Guid.Parse("4c5d6e7f-8a9b-4c0d-8e1f-2a3b4c5d6e02");

    private static readonly SessionStep UnitStep = new(SessionStepKind.IntroductionUnit, Empty: false, null);
    private static readonly SessionStep QuizStep = new(SessionStepKind.Quiz, Empty: false, 2);

    private readonly FakeWebSession login = new() { SignedIn = true };
    private readonly SessionWatch watch = new();
    private readonly Drafts drafts = new();
    private readonly ManualTime time = new();
    private readonly FakeQuiz answers = new();
    private readonly FakeBlockQuiz quizzes = new();
    private readonly FakeCheckQuestions checks = new();
    private readonly SessionAuthenticationState state;

    public SessionLoginTests()
    {
        Services.AddQuietAnswerSync();
        Services.AddSingleton(watch);
        Services.AddSingleton(drafts);
        Services.AddSingleton<TimeProvider>(time);
        Services.AddSingleton<IReturnSignal>(new FakeReturnSignal());
        Services.AddSingleton<ILearningMaterial>(new FakeLearningMaterial().Topics(new TopicInfo(Topic, "Photosynthese", [])));
        Services.AddSingleton<IQuiz>(answers);
        Services.AddSingleton<IBlockQuiz>(quizzes);
        Services.AddSingleton<ICheckQuestions>(checks);
        Services.AddSingleton<ISessionResults>(new FakeSessionResults().Round(CallOutcome<SessionReport>.Failed()));
        Services.AddSingleton<ITopicSummaries>(new FakeTopicSummaries().OnRequest(
            new TopicSummary(Topic, SummaryLength.Standard, SummaryStatus.Ready, "Standardtext.", null, true, [])));
        JSInterop.Mode = JSRuntimeMode.Loose;
        state = new SessionAuthenticationState(login, drafts, watch);
    }

    // The activity signal hears of it first, the time at the login doesn't count
    [Fact]
    public async Task Quiz_TickedAnswer_ComesBack_AndIsSentOnce()
    {
        await StartAsync(QuizStep);
        quizzes.Open(QuizOf());
        answers.Answer(Graded(First, 1));
        var before = RenderRunner();
        time.Advance(TimeSpan.FromSeconds(5));
        before.Find("#option-1").Change("1");
        watch.Report();

        await SignInAgainAsync(TimeSpan.FromMinutes(10));
        var after = RenderRunner();

        Assert.True(after.Find("#option-1").HasAttribute("checked"));
        Assert.Contains(FeedbackTexts.Session.AnswerBack, Alert(after));
        AssertFocusOnQuestion(after);
        Assert.Empty(answers.Answered);

        time.Advance(TimeSpan.FromSeconds(2));
        after.Find("form").Submit();

        Assert.Equal((First, 1, 7000), Assert.Single(answers.Answered));
        Assert.Null(Kept);
    }

    // The answer got through and only its grade was lost: the same attempt brings what is stored.
    [Fact]
    public async Task Quiz_AnswerSentAgain_ShowsTheStoredGrade_AndCountsOnce()
    {
        await StartAsync(QuizStep);
        quizzes.Open(QuizOf());
        answers.Answer(CallOutcome<GradedAnswer>.SignedOut).Answer(Graded(First, 0)).Answer(Graded(Second, 1));
        var before = RenderRunner();
        before.Find("#option-1").Change("1");
        before.Find("form").Submit();
        watch.Report();

        await SignInAgainAsync();
        var after = RenderRunner();
        after.Find("form").Submit();

        Assert.Equal([First, First], answers.Answered.Select(answer => answer.AttemptId));
        Assert.Contains(FeedbackTexts.Answer.Wrong, after.Find("#feedback-heading").TextContent);

        MoveOn(after);
        after.Find("#option-1").Change("1");
        after.Find("form").Submit();
        MoveOn(after);

        Assert.Equal("1 von 2 Fragen richtig.", after.Find(".block-quiz-tally").TextContent);
    }

    [Fact]
    public async Task Quiz_AnswerAlreadyCounted_GoesOnAtTheNextQuestion()
    {
        await StartAsync(QuizStep);
        quizzes.Open(QuizOf()).Open(QuizOf(firstAnswered: true));
        answers.Answer(CallOutcome<GradedAnswer>.SignedOut);
        var before = RenderRunner();
        before.Find("#option-1").Change("1");
        before.Find("form").Submit();
        watch.Report();

        await SignInAgainAsync();
        var after = RenderRunner();

        Assert.Equal("Zweite Frage?", after.Find("legend").TextContent);
        Assert.Empty(after.FindAll("input[checked]"));
        Assert.DoesNotContain(FeedbackTexts.Session.AnswerBack, after.Markup);
        Assert.Single(answers.Answered);
        Assert.Null(Kept);
    }

    [Fact]
    public async Task Quiz_SeveralTicks_ComeBack()
    {
        await StartAsync(QuizStep);
        quizzes.Open(QuizOf(QuestionTypes.MultipleChoice));
        var before = RenderRunner();
        before.Find("#option-0").Change(true);
        before.Find("#option-1").Change(true);
        watch.Report();

        await SignInAgainAsync();
        var after = RenderRunner();
        after.Find("form").Submit();

        var sent = Assert.Single(answers.AnsweredMany);
        Assert.Equal(First, sent.AttemptId);
        Assert.Equal([0, 1], sent.Options);
    }

    [Fact]
    public async Task Quiz_NotLoadedAfterTheLogin_KeepsTheAnswerForTheRetry()
    {
        await StartAsync(QuizStep);
        quizzes.Open(QuizOf()).Open(CallOutcome<BlockQuiz>.Failed()).Open(QuizOf());
        var before = RenderRunner();
        before.Find("#option-1").Change("1");
        watch.Report();

        await SignInAgainAsync();
        var after = RenderRunner();
        after.Find(".runner-content .state-actions button").Click();

        Assert.True(after.Find("#option-1").HasAttribute("checked"));
    }

    // Assessment brings the same questions again, the answered one marked
    [Fact]
    public async Task Unit_GoesOnAtTheOpenQuestion_WithTheSameAttempts()
    {
        await StartAsync(UnitStep, QuizStep);
        checks.Start(ChecksOf()).Start(ChecksOf(firstAnswered: true));
        answers.Answer(Graded(First, 1)).Answer(Graded(Second, 1));
        var before = RenderRunner();
        before.Find(".unit-actions button").Click();
        before.Find("#option-1").Change("1");
        before.Find("form").Submit();
        MoveOn(before);
        before.Find("#option-1").Change("1");
        watch.Report();

        await SignInAgainAsync();
        var after = RenderRunner();

        Assert.Equal("Zweite Frage?", after.Find("legend").TextContent);
        Assert.True(after.Find("#option-1").HasAttribute("checked"));
        AssertFocusOnQuestion(after);
        after.Find("form").Submit();
        MoveOn(after);

        Assert.Equal(2, checks.Started.Count);
        Assert.Single(checks.Started.Distinct());
        Assert.Single(checks.LookedFor);
        Assert.Equal([First, Second], answers.Answered.Select(answer => answer.AttemptId));
        Assert.Equal("2 von 2 Checkfragen richtig.", after.Find(".unit-tally").TextContent);
        Assert.Null(Kept);
    }

    [Fact]
    public async Task Unit_AnswerSentAgain_ShowsTheStoredGrade_AndCountsOnce()
    {
        await StartAsync(UnitStep, QuizStep);
        checks.Start(ChecksOf());
        answers.Answer(CallOutcome<GradedAnswer>.SignedOut).Answer(Graded(First, 0)).Answer(Graded(Second, 1));
        var before = RenderRunner();
        before.Find(".unit-actions button").Click();
        before.Find("#option-1").Change("1");
        before.Find("form").Submit();
        watch.Report();

        await SignInAgainAsync();
        var after = RenderRunner();
        after.Find("form").Submit();

        Assert.Equal([First, First], answers.Answered.Select(answer => answer.AttemptId));
        Assert.Contains(FeedbackTexts.Answer.Wrong, after.Find("#feedback-heading").TextContent);

        MoveOn(after);
        after.Find("#option-1").Change("1");
        after.Find("form").Submit();
        MoveOn(after);

        Assert.Equal("1 von 2 Checkfragen richtig.", after.Find(".unit-tally").TextContent);
    }

    // Left on the feedback: the question is done, the next one is open
    [Fact]
    public async Task Unit_LeftOnTheFeedback_GoesOnAtTheNextQuestion()
    {
        await StartAsync(UnitStep, QuizStep);
        checks.Start(ChecksOf()).Start(ChecksOf(firstAnswered: true));
        answers.Answer(Graded(First, 1));
        var before = RenderRunner();
        before.Find(".unit-actions button").Click();
        before.Find("#option-1").Change("1");
        before.Find("form").Submit();
        watch.Report();

        await SignInAgainAsync();
        var after = RenderRunner();

        Assert.Equal("Zweite Frage?", after.Find("legend").TextContent);
        Assert.Empty(after.FindAll("input[checked]"));
    }

    [Fact]
    public async Task Unit_LeftOnItsResult_ShowsItAgain()
    {
        await StartAsync(UnitStep, QuizStep);
        var asked = Asked(First, "Erste Frage?");
        checks.Start(new CheckQuestions(Topic, true, [new(asked)])).Start(new CheckQuestions(Topic, true, [new(asked, true, true)]));
        answers.Answer(Graded(First, 1));
        var before = RenderRunner();
        before.Find(".unit-actions button").Click();
        before.Find("#option-1").Change("1");
        before.Find("form").Submit();
        MoveOn(before);
        watch.Report();

        await SignInAgainAsync();
        var after = RenderRunner();

        Assert.Equal("1 von 1 Checkfragen richtig.", after.Find(".unit-tally").TextContent);
        Assert.NotNull(after.Find(".runner-go-on"));
        Assert.Equal(FeedbackTexts.NewTopicUnit.SummaryRead, after.Find(".unit-summary-line").TextContent);
    }

    [Fact]
    public async Task Unit_NotLoadedAfterTheLogin_KeepsTheAnswerForTheRetry()
    {
        await StartAsync(UnitStep, QuizStep);
        checks.Start(ChecksOf()).Start(CallOutcome<CheckQuestions>.Failed()).Start(ChecksOf());
        var before = RenderRunner();
        before.Find(".unit-actions button").Click();
        before.Find("#option-1").Change("1");
        watch.Report();

        await SignInAgainAsync();
        var after = RenderRunner();
        after.Find(".runner-content .state-actions button").Click();

        Assert.True(after.Find("#option-1").HasAttribute("checked"));
        AssertFocusOnQuestion(after);
    }

    [Fact]
    public async Task Unit_ChecksMetTheEndedLogin_AreLoadedAfterwards()
    {
        await StartAsync(UnitStep, QuizStep);
        checks.Start(CallOutcome<CheckQuestions>.SignedOut).Start(ChecksOf());
        var before = RenderRunner();
        before.Find(".unit-actions button").Click();
        watch.Report();

        await SignInAgainAsync();
        var after = RenderRunner();

        Assert.Equal("Erste Frage?", after.Find("legend").TextContent);
        Assert.Equal(2, checks.Started.Count);
    }

    // Thrown away, not hidden: the first account finds nothing either
    [Fact]
    public async Task AnotherAccount_ThrowsTheUnitAway()
    {
        await StartAsync(UnitStep, QuizStep);
        checks.Start(ChecksOf());
        var before = RenderRunner();
        before.Find(".unit-actions button").Click();
        before.Find("#option-1").Change("1");
        watch.Report();
        await DisposeComponentsAsync();
        Assert.NotNull(Kept);

        await SignInAsync("konto-b");
        Assert.Null(Kept);
        await SignInAsync(FakeWebSession.DefaultAccount);
        var after = RenderRunner();

        Assert.Null(Kept);
        Assert.NotEmpty(after.FindAll(".summary-text"));
        Assert.Empty(after.FindAll("legend"));
    }

    // Moved on, over or replaced on another device: the draft is gone for good
    [Theory]
    [InlineData("moved on")]
    [InlineData("another session")]
    [InlineData("done")]
    [InlineData("gone")]
    public async Task ServerElsewhere_Wins(string elsewhere)
    {
        var sessions = await StartAsync(UnitStep, QuizStep);
        checks.Start(ChecksOf());
        quizzes.Open(QuizOf());
        var before = RenderRunner();
        before.Find(".unit-actions button").Click();
        before.Find("#option-1").Change("1");
        watch.Report();
        sessions.Answer("start", elsewhere switch
        {
            "moved on" => CallOutcome<SessionInfo>.Ok(sessions.Session with { CurrentStep = 1 }),
            "another session" => CallOutcome<SessionInfo>.Ok(sessions.Session with { Id = Guid.NewGuid() }),
            "done" => new(CallResult.Rejected),
            _ => new(CallResult.NotFound),
        });

        await SignInAgainAsync();
        Assert.NotNull(Kept);
        var after = RenderRunner();

        Assert.Null(Kept);
        Assert.Empty(after.FindAll("input[checked]"));
        Assert.Equal(elsewhere == "another session", after.FindAll(".summary-text").Count > 0);
    }

    [Fact]
    public async Task BrokenOffHere_KeepsNothing()
    {
        await StartAsync(QuizStep);
        quizzes.Open(QuizOf());
        var view = RenderRunner();
        view.Find("#option-1").Change("1");
        watch.Report();
        view.Find(".runner-abort-button").Click();
        view.Find(".runner-abort-confirm").Click();

        await DisposeComponentsAsync();

        Assert.Null(Kept);
    }

    [Fact]
    public async Task LoginStillGood_KeepsNothing()
    {
        await StartAsync(QuizStep);
        quizzes.Open(QuizOf());
        RenderRunner().Find("#option-1").Change("1");

        await DisposeComponentsAsync();

        Assert.Null(Kept);
    }

    private SessionDraft? Kept => drafts.Find<SessionDraft>(nameof(SessionDraft));

    private static string Alert(IRenderedComponent<SessionRunnerView> view) => view.Find(".quiz-form [role=alert]").TextContent;

    private static void MoveOn(IRenderedComponent<SessionRunnerView> view) => view.Find(".quiz-feedback ~ .quiz-actions button").Click();

    private void AssertFocusOnQuestion(IRenderedComponent<SessionRunnerView> view) =>
        Assert.Equal(
            view.Find("legend").GetAttribute("blazor:elementreference"),
            ((Microsoft.AspNetCore.Components.ElementReference)JSInterop.Invocations["Blazor._internal.domWrapper.focus"][^1].Arguments[0]!).Id);

    private static AskedQuestion Asked(Guid id, string text) => new(id, Topic, Guid.NewGuid(), text, ["Nein", "Ja"], 1);

    private static CheckQuestions ChecksOf(bool firstAnswered = false) =>
        new(Topic, true, [new(Asked(First, "Erste Frage?"), firstAnswered, firstAnswered ? true : null), new(Asked(Second, "Zweite Frage?"))]);

    // What is right is always option 1
    private static GradedAnswer Graded(Guid id, int option) => new(id, option, option == 1, 1, "Erklärung", 1000);

    private static BlockQuiz QuizOf(string type = QuestionTypes.SingleChoice, bool firstAnswered = false) => new(
        Guid.NewGuid(),
        Block,
        Topic,
        [
            new BlockQuizQuestion(First, Topic, Guid.NewGuid(), "Erste Frage?", ["Nein", "Ja"], 1, firstAnswered, firstAnswered ? true : null, type),
            new BlockQuizQuestion(Second, Topic, Guid.NewGuid(), "Zweite Frage?", ["Nein", "Ja"], 1, false, null, type),
        ],
        false);

    private async Task<FakeSessions> StartAsync(params SessionStep[] steps)
    {
        await state.GetAuthenticationStateAsync();
        var sessions = new FakeSessions(FakeSessions.Of(steps));
        Services.AddSingleton<ISessions>(sessions);
        return sessions;
    }

    private IRenderedComponent<SessionRunnerView> RenderRunner() =>
        Render<SessionRunnerView>(parameters => parameters.Add(p => p.BlockId, Block));

    private async Task SignInAgainAsync(TimeSpan away = default)
    {
        await DisposeComponentsAsync();
        time.Advance(away);
        await SignInAsync(FakeWebSession.DefaultAccount);
    }

    private async Task SignInAsync(string account)
    {
        login.NextAccount = account;
        await login.SignInAsync("ben", "passwort", Xunit.TestContext.Current.CancellationToken);
        await state.Refresh();
    }
}