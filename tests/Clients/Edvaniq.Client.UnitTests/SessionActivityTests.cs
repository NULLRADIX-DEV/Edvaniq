using System.Net;

using Bunit;

using Edvaniq.Client.Core;
using Edvaniq.Client.UI.Feedback;
using Edvaniq.Client.UI.Pages;
using Edvaniq.Client.UI.Shell;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;

namespace Edvaniq.Client.UnitTests;

// #399: the runner passes the user's activity on, beside everything else and without a word
public sealed class SessionActivityTests : BunitContext
{
    private static readonly Guid Topic = Guid.Parse("5f0c4a3e-1b2d-4c5e-8f9a-0b1c2d3e4f50");
    private static readonly Guid Block = Guid.Parse("2e3f4a5b-6c7d-4e8f-9a0b-1c2d3e4f5a62");

    private static readonly SessionStep Quiz = new(SessionStepKind.Quiz, Empty: false, 3);
    private static readonly SessionStep Unknown = new(null, Empty: false, null);

    private readonly BunitJSModuleInterop module;
    private readonly BunitJSModuleInterop watch;

    public SessionActivityTests()
    {
        Services.AddQuietAnswerSync();
        Services.AddSingleton<TimeProvider>(new ManualTime());
        Services.AddSingleton(new RetryTiming(TimeSpan.FromHours(1), TimeSpan.FromHours(1), TimeSpan.Zero, TimeSpan.FromHours(1)));
        Services.AddSingleton<ILearningMaterial>(new FakeLearningMaterial().Topics(new TopicInfo(Topic, "Photosynthese", [])));
        Services.AddSingleton<IQuiz>(new FakeQuiz());
        Services.AddSingleton<ISessionResults>(new FakeSessionResults().Round(CallOutcome<SessionReport>.Failed()));
        Services.AddSingleton<IBlockQuiz>(new FakeBlockQuiz().Open(new BlockQuiz(
            Guid.NewGuid(),
            Block,
            Topic,
            [new BlockQuizQuestion(Guid.NewGuid(), Topic, Guid.NewGuid(), "Wo findet die Lichtreaktion statt?", ["Im Zellkern", "In den Thylakoiden"], 1,
                false, null, QuestionTypes.SingleChoice)],
            false)));
        JSInterop.Mode = JSRuntimeMode.Loose;
        module = JSInterop.SetupModule(ActivityWatch.Module);
        watch = module.SetupModule("watch", _ => true);
        watch.SetupVoid("stop").SetVoidResult();
    }

    [Fact]
    public async Task OnAStep_ActivityGoesToTheSession()
    {
        var sessions = new FakeSessions(FakeSessions.Of(Quiz));
        var view = RenderRunner(sessions);

        await view.InvokeAsync(Self().Active);

        Assert.Equal([sessions.Session.Id], sessions.Activity);
        Assert.Equal(TimeSpan.FromSeconds(30).TotalMilliseconds, module.VerifyInvoke("watch").Arguments[1]);
    }

    // One at a time, the next one goes out once the first is through
    [Fact]
    public async Task WhileOneIsOnItsWay_TheNextIsDropped()
    {
        var gate = new TaskCompletionSource();
        var sessions = new FakeSessions(FakeSessions.Of(Quiz)) { OnActivity = (_, _) => gate.Task };
        var view = RenderRunner(sessions);

        await view.InvokeAsync(Self().Active);
        await view.InvokeAsync(Self().Active);
        Assert.Single(sessions.Activity);

        await view.InvokeAsync(gate.SetResult);
        await view.InvokeAsync(Self().Active);
        Assert.Equal(2, sessions.Activity.Count);
    }

    // A signal still on its way holds nothing up, and its late 409 says nothing
    [Fact]
    public async Task SignalOnItsWay_HoldsUpNeitherGoingOnNorFinishing()
    {
        var answer = new TaskCompletionSource<HttpResponseMessage>();
        var sessions = new FakeSessions(FakeSessions.Of(Unknown, Unknown)) { OnActivity = Http(_ => answer.Task).ReportActivityAsync };
        var view = RenderRunner(sessions);
        await view.InvokeAsync(Self().Active);

        view.Find(".runner-go-on").Click();
        view.Find(".runner-go-on").Click();

        Assert.Equal([$"start {Block:D}", "advance 1", "complete"], sessions.Calls);
        var done = view.Markup;
        await view.InvokeAsync(() => answer.SetResult(new HttpResponseMessage(HttpStatusCode.Conflict)));
        Assert.Equal(done, view.Markup);
        Assert.Contains(FeedbackTexts.Runner.DoneStep, view.Find("#runner-heading").TextContent, StringComparison.Ordinal);
    }

    // A run-out login reaches the shell only, the step and the picked answer stay
    [Fact]
    public async Task LoginRanOut_TellsTheShell_AndKeepsThePickedAnswer()
    {
        var login = new SessionWatch();
        var sessions = new FakeSessions(FakeSessions.Of(Quiz))
        {
            OnActivity = Http(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized)), login).ReportActivityAsync,
        };
        var view = RenderRunner(sessions);
        view.Find("#option-1").Change("1");
        var before = view.Markup;

        await view.InvokeAsync(Self().Active);

        Assert.True(login.Ended);
        Assert.Equal(before, view.Markup);
        Assert.True(view.Find("#option-1").HasAttribute("checked"));
        Assert.Equal("Schritt 1 von 2: Quiz", view.Find("#runner-heading").TextContent);
    }

    [Fact]
    public async Task AfterTheEnd_TheScriptStops()
    {
        var sessions = new FakeSessions(FakeSessions.Of(Unknown));
        var view = RenderRunner(sessions);
        var self = Self();

        view.Find(".runner-go-on").Click();

        view.WaitForAssertion(() => Assert.Single(watch.Invocations["stop"]));
        await view.InvokeAsync(self.Active);
        Assert.Empty(sessions.Activity);
    }

    [Fact]
    public async Task LeavingTheRunner_StopsTheScript_AndTheSignal()
    {
        var cancelled = false;
        var sessions = new FakeSessions(FakeSessions.Of(Quiz))
        {
            OnActivity = (_, token) =>
            {
                token.Register(() => cancelled = true);
                return new TaskCompletionSource().Task;
            },
        };
        var view = RenderRunner(sessions);
        var reference = Reference();
        await view.InvokeAsync(reference.Value.Active);

        await DisposeComponentsAsync();

        Assert.True(cancelled);
        Assert.Single(watch.Invocations["stop"]);
        Assert.Throws<ObjectDisposedException>(() => reference.Value);
    }

    // Without a session on a step nobody listens
    [Fact]
    public void FailedStart_ListensToNothing()
    {
        RenderRunner(new FakeSessions(FakeSessions.Of(Quiz)).Answer("start", CallOutcome<SessionInfo>.Failed()));

        Assert.Empty(module.Invocations["watch"]);
    }

    private DotNetObjectReference<ActivityWatch> Reference() =>
        Assert.IsType<DotNetObjectReference<ActivityWatch>>(module.VerifyInvoke("watch").Arguments[0]);

    private ActivityWatch Self() => Reference().Value;

    private IRenderedComponent<SessionRunnerView> RenderRunner(FakeSessions sessions)
    {
        Services.AddSingleton<ISessions>(sessions);
        return Render<SessionRunnerView>(parameters => parameters.Add(p => p.BlockId, Block));
    }

    private static HttpSessions Http(Func<HttpRequestMessage, Task<HttpResponseMessage>> answer, SessionWatch? login = null) =>
        new(new HttpClient(new SessionWatchHandler(login ?? new SessionWatch()) { InnerHandler = new Handler(answer) })
        {
            BaseAddress = new Uri("https://edvaniq.test/"),
        });

    private sealed class Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => answer(request);
    }
}