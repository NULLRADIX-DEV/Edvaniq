using Bunit;
using Bunit.TestDoubles;

using Edvaniq.Client.Core;
using Edvaniq.Client.UI.Feedback;
using Edvaniq.Client.UI.Pages;

using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Client.UnitTests;

// #397: lost connections are asked again, a second device leads to the one running session
public sealed class SessionResumeTests : BunitContext
{
    private const string TraceId = "4bf92f3577b34da6a3ce929d0e0e4736";

    private static readonly Guid Topic = Guid.Parse("5f0c4a3e-1b2d-4c5e-8f9a-0b1c2d3e4f50");
    private static readonly Guid Block = Guid.Parse("2e3f4a5b-6c7d-4e8f-9a0b-1c2d3e4f5a62");
    private static readonly Guid OtherBlock = Guid.Parse("7c8d9e0f-1a2b-4c3d-8e4f-5a6b7c8d9e0f");

    private static readonly SessionStep Review = new(SessionStepKind.Review, Empty: true, null);
    private static readonly SessionStep Unit = new(SessionStepKind.IntroductionUnit, Empty: false, null);
    private static readonly SessionStep Quiz = new(SessionStepKind.Quiz, Empty: false, 3);

    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

    private readonly FakeReturnSignal signal = new();
    private readonly ManualTime time = new();

    private static string StartCall => $"start {Block:D}";

    public SessionResumeTests()
    {
        Services.AddQuietAnswerSync();
        Services.AddSingleton<TimeProvider>(time);
        Services.AddSingleton<IReturnSignal>(signal);
        Services.AddSingleton<ILearningMaterial>(new FakeLearningMaterial().Topics(new TopicInfo(Topic, "Photosynthese", [])));
        Services.AddSingleton<IQuiz>(new FakeQuiz());
        Services.AddSingleton<ISessionResults>(new FakeSessionResults().Round(CallOutcome<SessionReport>.Failed(TraceId)));
        Services.AddSingleton<IBlockQuiz>(new FakeBlockQuiz().Open(new BlockQuiz(
            Guid.NewGuid(),
            Block,
            Topic,
            [new BlockQuizQuestion(Guid.NewGuid(), Topic, Guid.NewGuid(), "Wo findet die Lichtreaktion statt?", ["Im Zellkern", "In den Thylakoiden"], 1,
                false, null, QuestionTypes.SingleChoice)],
            false)));
        Services.AddSingleton(new SummaryPolling(Interval: TimeSpan.FromMilliseconds(10), Limit: TimeSpan.FromMilliseconds(60)));
        Services.AddSingleton<ITopicSummaries>(new FakeTopicSummaries().OnRequest(
            new TopicSummary(Topic, SummaryLength.Standard, SummaryStatus.Ready, "Standardtext.", null, true, [])));
        Services.AddSingleton<ICheckQuestions>(new FakeCheckQuestions().Start(new CheckQuestions(Topic, false, [])));
        Services.AddSingleton(new RetryTiming(TimeSpan.FromMilliseconds(10), TimeSpan.FromMilliseconds(10), TimeSpan.Zero, TimeSpan.Zero)
        {
            RetryCap = TimeSpan.FromMilliseconds(40),
            GiveUpAfter = TimeSpan.FromMilliseconds(300),
        });
        JSInterop.Mode = JSRuntimeMode.Loose;
    }

    // AC: after a lost connection the step goes on by itself and says it is back
    [Fact]
    public void StepFailed_AsksAgainByItself_AndSaysItIsBack()
    {
        var sessions = Running(step: 1)
            .Answer("advance", CallOutcome<SessionInfo>.Failed(TraceId))
            .Answer("advance", CallOutcome<SessionInfo>.Failed(TraceId));
        var again = new TaskCompletionSource();
        (sessions.Gate, sessions.FreeCalls) = (again, 2);
        var view = RenderRunner(sessions);
        GoOn(view);

        Assert.Contains(FeedbackTexts.Runner.StepFailed, Status(view), StringComparison.Ordinal);
        Assert.Contains(FeedbackTexts.Connection.StillAsking, Status(view), StringComparison.Ordinal);
        again.SetResult();

        view.WaitForAssertion(() => Assert.Equal("Schritt 2 von 3: Quiz", view.Find("#runner-heading").TextContent), Wait);
        Assert.Equal([StartCall, "advance 2", "advance 2", "advance 2"], sessions.Calls);
        Assert.Contains(FeedbackTexts.Connection.BackOnline, view.Find(".runner-back").TextContent, StringComparison.Ordinal);
        Assert.DoesNotContain(FeedbackTexts.Connection.StillAsking, Status(view), StringComparison.Ordinal);
        Assert.Empty(view.FindAll(".state-actions"));
    }

    // The hint is said once: failed rounds leave the status as it was
    [Fact]
    public async Task AskingAgain_KeepsTheHint_WhileItFails()
    {
        Services.AddSingleton(new RetryTiming(TimeSpan.FromMilliseconds(10), TimeSpan.FromMilliseconds(10), TimeSpan.Zero, TimeSpan.Zero)
        {
            RetryCap = TimeSpan.FromMilliseconds(20),
            GiveUpAfter = TimeSpan.FromMinutes(1),
        });
        var sessions = Running(step: 1);
        for (var i = 0; i < 10_000; i++)
        {
            sessions.Answer("advance", CallOutcome<SessionInfo>.Failed(i == 0 ? TraceId : "0af7651916cd43dd8448eb211c80319c"));
        }

        var view = RenderRunner(sessions);
        GoOn(view);
        var first = Status(view);

        // failed rounds don't render, so poll the calls instead of waiting for a render
        while (sessions.Calls.Count < 4)
        {
            await Task.Delay(10, Xunit.TestContext.Current.CancellationToken);
        }

        Assert.Equal(first, Status(view));
        Assert.Contains(TraceId, first, StringComparison.Ordinal);
    }

    // Like the material list: after the limit only the button is left, and the hint says so calmly
    [Fact]
    public async Task AskingAgain_StopsAtTheLimit()
    {
        var sessions = Running(step: 1);
        for (var i = 0; i < 100; i++)
        {
            sessions.Answer("advance", CallOutcome<SessionInfo>.Failed(TraceId));
        }

        var view = RenderRunner(sessions);
        GoOn(view);

        view.WaitForAssertion(() => Assert.Contains(FeedbackTexts.Runner.StoppedAsking, Status(view), StringComparison.Ordinal), Wait);
        Assert.DoesNotContain(FeedbackTexts.Connection.StillAsking, Status(view), StringComparison.Ordinal);
        var calls = sessions.Calls.Count;
        Assert.True(calls > 3);
        await Task.Delay(200, Xunit.TestContext.Current.CancellationToken);

        Assert.Equal(calls, sessions.Calls.Count);
        Assert.Single(view.FindAll(".state-actions button"));
    }

    // A lost login stops the asking at once, the shell leads to the login
    [Fact]
    public async Task AskingAgain_StopsAtOnce_WhenSignedOut()
    {
        var sessions = Running(step: 1)
            .Answer("advance", CallOutcome<SessionInfo>.Failed(TraceId))
            .Answer("advance", new CallOutcome<SessionInfo>(CallResult.SignedOut))
            .Answer("advance", CallOutcome<SessionInfo>.Failed(TraceId));
        var view = RenderRunner(sessions);
        GoOn(view);

        view.WaitForAssertion(() => Assert.Equal(2, sessions.Calls.Count(call => call == "advance 2")), Wait);
        await Task.Delay(200, Xunit.TestContext.Current.CancellationToken);

        Assert.Equal(2, sessions.Calls.Count(call => call == "advance 2"));
        Assert.Empty(view.FindAll(".runner-back"));
    }

    // A failed start is asked again the same way
    [Fact]
    public void StartFailed_AsksAgainByItself()
    {
        var sessions = Running(step: 1).Answer("start", CallOutcome<SessionInfo>.Failed(TraceId));
        var again = new TaskCompletionSource();
        (sessions.Gate, sessions.FreeCalls) = (again, 1);
        var view = RenderRunner(sessions);

        Assert.Contains(FeedbackTexts.Connection.StillAsking, Status(view), StringComparison.Ordinal);
        again.SetResult();

        view.WaitForAssertion(() => Assert.Equal("Schritt 1 von 3: Neues Thema", view.Find("#runner-heading").TextContent), Wait);
        Assert.Equal([StartCall, StartCall], sessions.Calls);
        Assert.Single(view.FindAll(".runner-back"));
    }

    // Ended meanwhile: asking again ends here with the hint
    [Fact]
    public void AskingAgain_EndedMeanwhile_EndsHere()
    {
        var sessions = Running(step: 1)
            .Answer("advance", CallOutcome<SessionInfo>.Failed(TraceId))
            .Answer("advance", new CallOutcome<SessionInfo>(CallResult.Rejected));
        var view = RenderRunner(sessions);
        GoOn(view);

        view.WaitForAssertion(() => Assert.Equal(FeedbackTexts.Runner.Ended, view.Find("#runner-heading").TextContent), Wait);
        Assert.Equal(FeedbackTexts.Runner.EndedElsewhere, view.Find(".runner-ended-elsewhere").TextContent);
        Assert.Equal([StartCall, "advance 2", "advance 2", "get"], sessions.Calls);
    }

    // A88: another block's running session goes first, its address only from Planning's answer
    [Fact]
    public void Start_FindsAnotherBlocksSession_AndGoesThere()
    {
        var sessions = new FakeSessions(FakeSessions.Of(Review, Unit, Quiz) with { BlockId = OtherBlock, Existing = true, CurrentStep = 1 });
        RenderRunner(sessions);

        var navigation = Services.GetRequiredService<BunitNavigationManager>();
        Assert.Equal($"http://localhost/lernen/{OtherBlock:D}?andere=true", navigation.Uri);
        Assert.True(navigation.History.First().Options.ReplaceHistoryEntry);
    }

    // A88: a bonus page finds a block's session running, and the other way round
    [Theory]
    [InlineData(true, false, "lernen/{0}?andere=true")]
    [InlineData(false, true, "lernen/bonus?andere=true")]
    public void Start_FindsTheOtherKind_AndGoesThere(bool bonusPage, bool bonusSession, string path)
    {
        var sessions = new FakeSessions(FakeSessions.Of(Review, Quiz) with { Existing = true, Bonus = bonusSession });
        Services.AddSingleton<ISessions>(sessions);
        Render<SessionRunnerView>(parameters => parameters.Add(p => p.BlockId, bonusPage ? Guid.Empty : Block).Add(p => p.Bonus, bonusPage));

        Assert.Equal($"http://localhost/{string.Format(System.Globalization.CultureInfo.InvariantCulture, path, Block)}",
            Services.GetRequiredService<BunitNavigationManager>().Uri);
    }

    // Same block running needs no hint, a reload and another device look alike
    [Fact]
    public void Start_FindsThisBlocksSession_WithoutAHint()
    {
        var view = RenderRunner(Running(step: 1));

        Assert.Equal("Schritt 1 von 3: Neues Thema", view.Find("#runner-heading").TextContent);
        Assert.Empty(view.FindAll(".runner-other-session"));
        Assert.Equal("http://localhost/", Services.GetRequiredService<BunitNavigationManager>().Uri);
    }

    // A88: sent here, the runner says why, also past an empty review, focus on the heading
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void SentHere_SaysItIsTheOpenSession(int step)
    {
        Services.AddSingleton<ISessions>(Running(step));
        var navigation = Services.GetRequiredService<BunitNavigationManager>();
        navigation.NavigateTo($"lernen/{Block:D}?andere=true");
        var view = Render<SessionRunnerView>(parameters => parameters.Add(p => p.BlockId, Block).Add(p => p.OtherSession, true));

        view.WaitForAssertion(() => Assert.Equal("Schritt 1 von 3: Neues Thema", view.Find("#runner-heading").TextContent), Wait);
        Assert.Equal(FeedbackTexts.Runner.OtherSession, view.Find(".runner-other-session p").TextContent);
        Assert.Equal(ReferenceId(view.Find("#runner-heading")), Focused()[^1]);
        Assert.Equal($"http://localhost/lernen/{Block:D}", navigation.Uri);
        Assert.True(navigation.History.First().Options.ReplaceHistoryEntry);
    }

    // After the limit the hint names the button by its label
    [Fact]
    public void StoppedAsking_NamesTheButton() =>
        Assert.Contains($"„{FeedbackTexts.Connection.Retry}“", FeedbackTexts.Runner.StoppedAsking, StringComparison.Ordinal);

    // Back in the tab the runner looks once, a step done elsewhere shows with a hint
    [Fact]
    public void Return_MovedOnElsewhere_FollowsWithAHint()
    {
        var sessions = Running(step: 1);
        var view = RenderRunner(sessions);
        sessions.Answer("get", CallOutcome<SessionInfo>.Ok(sessions.Session with { CurrentStep = 2 }));

        signal.Return();

        view.WaitForAssertion(() => Assert.Equal("Schritt 2 von 3: Quiz", view.Find("#runner-heading").TextContent), Wait);
        Assert.Equal(FeedbackTexts.Runner.MovedOn, view.Find(".runner-moved-on p").TextContent);
        Assert.Equal(ReferenceId(view.Find("#runner-heading")), Focused()[^1]);
        Assert.Equal([StartCall, "get"], sessions.Calls);
    }

    // Once per return, not on a beat: quick returns count once, a later one asks again
    [Fact]
    public async Task Return_AsksOncePerReturn()
    {
        var sessions = Running(step: 1);
        RenderRunner(sessions);

        signal.Return();
        signal.Return();
        await Task.Delay(100, Xunit.TestContext.Current.CancellationToken);
        Assert.Equal([StartCall, "get"], sessions.Calls);

        time.Advance(TimeSpan.FromSeconds(5));
        signal.Return();
        await Task.Delay(100, Xunit.TestContext.Current.CancellationToken);

        Assert.Equal([StartCall, "get", "get"], sessions.Calls);
    }

    // AC: ended on another device, the return says so with the way home
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Return_EndedElsewhere_SaysSo(bool gone)
    {
        var sessions = Running(step: 1);
        var view = RenderRunner(sessions);
        sessions.Answer("get", gone
            ? new CallOutcome<SessionInfo>(CallResult.NotFound)
            : CallOutcome<SessionInfo>.Ok(sessions.Session with { Outcome = SessionOutcome.Completed }));

        signal.Return();

        view.WaitForAssertion(() => Assert.Equal(FeedbackTexts.Runner.Ended, view.Find("#runner-heading").TextContent), Wait);
        Assert.Equal(FeedbackTexts.Runner.EndedElsewhere, view.Find(".runner-ended-elsewhere").TextContent);
        Assert.Equal("", view.Find(".runner-home").GetAttribute("href"));
    }

    // A failed look on return stays quiet, the step stays as it was
    [Fact]
    public async Task Return_Failed_StaysQuiet()
    {
        var sessions = Running(step: 1);
        var view = RenderRunner(sessions);
        sessions.Answer("get", CallOutcome<SessionInfo>.Failed(TraceId));

        signal.Return();
        await Task.Delay(100, Xunit.TestContext.Current.CancellationToken);

        Assert.Equal("Schritt 1 von 3: Neues Thema", view.Find("#runner-heading").TextContent);
        Assert.DoesNotContain(TraceId, view.Markup, StringComparison.Ordinal);
    }

    // #425: a double click, or a click while the runner itself is asking, stays one call
    [Theory]
    [InlineData("start", false)]
    [InlineData("start", true)]
    [InlineData("abort", false)]
    [InlineData("abort", true)]
    public async Task Retry_IsOneCall(string call, bool runnerIsAsking)
    {
        if (!runnerIsAsking)
        {
            Services.AddSingleton(new RetryTiming(TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1), TimeSpan.Zero, TimeSpan.Zero));
        }

        var (first, second) = (new TaskCompletionSource(), new TaskCompletionSource());
        var sessions = Running(step: 1).Answer(call, CallOutcome<SessionInfo>.Failed(TraceId));
        (sessions.GatedCall, sessions.Gate) = (call, first);
        var view = RenderRunner(sessions);
        if (call == "abort")
        {
            view.Find(".runner-abort-button").Click();
            view.Find(".runner-abort-confirm").Click();
        }

        sessions.Gate = second;
        first.SetResult();
        view.WaitForAssertion(() => Assert.Single(view.FindAll(".runner-status ~ .state-actions")), Wait);
        while (runnerIsAsking && Count() < 2)
        {
            await Task.Delay(10, Xunit.TestContext.Current.CancellationToken);
        }

        var retry = view.Find(".runner-status ~ .state-actions button");
        var clicks = Task.WhenAll(retry.ClickAsync(new()), retry.ClickAsync(new()));
        if (!runnerIsAsking)
        {
            // the click only queues up while the renderer is still busy
            view.WaitForAssertion(
                () => Assert.Equal(FeedbackTexts.Connection.Retrying, view.Find(".runner-status ~ .state-actions button").TextContent), Wait);
        }

        await Task.Delay(200, Xunit.TestContext.Current.CancellationToken);
        Assert.Equal(2, Count());

        second.SetResult();
        await clicks;
        view.WaitForAssertion(() => Assert.Empty(view.FindAll(".runner-status ~ .state-actions")), Wait);
        await Task.Delay(200, Xunit.TestContext.Current.CancellationToken);
        Assert.Equal(2, Count());

        int Count() => sessions.Calls.Count(made => made.StartsWith(call, StringComparison.Ordinal));
    }

    private static FakeSessions Running(int step) =>
        new(FakeSessions.Of(Review, Unit, Quiz) with { Existing = true, CurrentStep = step });

    private IRenderedComponent<SessionRunnerView> RenderRunner(FakeSessions sessions)
    {
        Services.AddSingleton<ISessions>(sessions);
        return Render<SessionRunnerView>(parameters => parameters.Add(p => p.BlockId, Block));
    }

    private static void GoOn(IRenderedComponent<SessionRunnerView> view)
    {
        view.Find(".unit-actions button").Click();
        view.Find(".unit-no-checks button").Click();
        view.Find(".runner-go-on").Click();
    }

    private static string Status(IRenderedComponent<SessionRunnerView> view) => view.Find(".runner-status").TextContent;

    private List<string> Focused() =>
        [.. JSInterop.Invocations
            .Where(invocation => invocation.Identifier.EndsWith("focus", StringComparison.Ordinal))
            .Select(invocation => Assert.IsType<ElementReference>(invocation.Arguments[0]).Id)];

    private static string ReferenceId(AngleSharp.Dom.IElement element) => element.Attributes
        .Single(attribute => attribute.Name.Equals("blazor:elementReference", StringComparison.OrdinalIgnoreCase)).Value;
}