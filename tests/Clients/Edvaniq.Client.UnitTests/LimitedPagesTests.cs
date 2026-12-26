using System.Diagnostics;

using Bunit;

using Edvaniq.Client.Core;
using Edvaniq.Client.UI.Feedback;
using Edvaniq.Client.UI.Pages;
using Edvaniq.Client.UI.Shell;

using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Client.UnitTests;

// #484: a page that asks by itself waits out a limit and goes on, and nothing the user did gets lost.
public sealed class LimitedPagesTests : BunitContext
{
    private const string Sentence = "Zu viele Anfragen in kurzer Zeit. Warte einen Moment und versuch es dann noch einmal.";

    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan Pause = TimeSpan.FromMilliseconds(150);

    private static readonly Guid Topic = Guid.Parse("5f0c4a3e-1b2d-4c5e-8f9a-0b1c2d3e4f50");
    private static readonly Guid Attempt = Guid.Parse("0b6f7a1e-6a5d-4a8e-9a11-2b9f1c3d4e01");
    private static readonly TopicInfo Photosynthesis = new(Topic, "Photosynthese", []);
    private static readonly DateOnly Today = new(2026, 12, 22);

    // long enough to see each state
    private static readonly RetryTiming Slow = new(
        TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1), TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));

    private readonly FakeReturnSignal signal = new();

    public LimitedPagesTests()
    {
        Services.AddQuietProgress();
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddSingleton<IReturnSignal>(signal);
        Services.AddSingleton<ILearningGoals>(new FakeLearningGoals());
        Services.AddSingleton(new RetryTiming(
            TimeSpan.FromMilliseconds(10), TimeSpan.FromMilliseconds(10), TimeSpan.FromSeconds(1), TimeSpan.FromMinutes(1)));
    }

    // without an interval the second call runs before the first load has ended
    [Theory]
    [InlineData(10)]
    [InlineData(0)]
    public async Task Material_KeepsItsDisplay_WaitsAsTold_AndGoesOn(int interval)
    {
        Services.AddSingleton(new RetryTiming(
            TimeSpan.FromMilliseconds(interval), TimeSpan.FromMilliseconds(10), TimeSpan.FromSeconds(1), TimeSpan.FromMinutes(1)));
        var material = new FakeLearningMaterial()
            .Documents(Document(DocumentStatus.Analyzing))
            .Documents(Limited<IReadOnlyList<DocumentInfo>>(TimeSpan.FromSeconds(1)))
            .Documents(Document(DocumentStatus.Ready))
            .Topics()
            .Topics(Photosynthesis);
        material.ListGate = new TaskCompletionSource();
        material.GatedFrom = 3;
        Services.AddSingleton<ILearningMaterial>(material);
        var page = Show<Topics>();

        // the next call comes after the pause, until its answer the page shows what it showed before
        await material.GateReached.Task.WaitAsync(Wait, Xunit.TestContext.Current.CancellationToken);
        Assert.True(Stopwatch.GetElapsedTime(material.DocumentCallTimes[1], material.DocumentCallTimes[2]) > TimeSpan.FromMilliseconds(900));
        Assert.Contains("„Skript Bio“ wird analysiert", page.Find("[role=status]").TextContent);
        Assert.Empty(page.FindAll(".connection-problem"));

        material.ListGate.SetResult();
        page.WaitForAssertion(() => Assert.NotEmpty(page.FindAll(".topic-list")), Wait);
        Assert.Empty(page.FindAll(".connection-problem"));
        Assert.DoesNotContain(FeedbackTexts.Connection.BackOnline, page.Markup);
    }

    // The analysis is over, but the call for its topics hits the limit: they still come by themselves.
    [Fact]
    public void Material_TopicsBehindALimit_StillAppear()
    {
        Services.AddSingleton<ILearningMaterial>(new FakeLearningMaterial()
            .Documents(Document(DocumentStatus.Analyzing))
            .Documents(Document(DocumentStatus.Ready))
            .Topics()
            .Topics(Limited<IReadOnlyList<TopicInfo>>(Pause))
            .Topics(Photosynthesis));

        var page = Show<Topics>();

        page.WaitForAssertion(() => Assert.NotEmpty(page.FindAll(".topic-list")), Wait);
        Assert.Empty(page.FindAll(".connection-problem"));
    }

    [Fact]
    public void Summary_StillBeingWritten_WaitsAsTold_AndAppears()
    {
        Services.AddSingleton(new SummaryPolling(TimeSpan.FromMilliseconds(10), TimeSpan.FromSeconds(30)));
        Services.AddSingleton<ILearningMaterial>(new FakeLearningMaterial().Topics(Photosynthesis));
        var summaries = new FakeTopicSummaries()
            .OnRequest(new TopicSummary(Topic, SummaryLength.Standard, SummaryStatus.Pending, null, null, true, []))
            .OnGet(SummaryLength.Standard, Limited<TopicSummary>(Pause))
            .OnGet(new TopicSummary(Topic, SummaryLength.Standard, SummaryStatus.Ready, "Standardtext.", null, true, []));
        Services.AddSingleton<ITopicSummaries>(summaries);

        var page = Show<Summary>(parameters => parameters.Add(p => p.TopicId, Topic));

        page.WaitForAssertion(() => Assert.Contains("Standardtext.", page.Markup), Wait);
        Assert.Equal(2, summaries.Read.Count);
    }

    // The runner says what is going on, keeps the session and gets on by itself.
    [Fact]
    public void Runner_SaysWhy_AndStartsByItself()
    {
        var sessions = new FakeSessions(FakeSessions.Of(new SessionStep(SessionStepKind.IntroductionUnit, Empty: false, null)))
            .Answer("start", Limited<SessionInfo>(TimeSpan.FromSeconds(2)));
        AddRunner(sessions);

        var view = Show<SessionRunnerView>(parameters => parameters.Add(p => p.BlockId, sessions.Session.BlockId));

        AssertExplained(view.Find(".connection-problem").TextContent, FeedbackTexts.Runner.StartFailed);
        view.WaitForAssertion(() => Assert.NotEmpty(view.FindAll("#runner-heading")), Wait);
        Assert.Equal(2, sessions.Calls.Count);
        Assert.DoesNotContain(FeedbackTexts.Connection.BackOnline, view.Markup);
    }

    // The hint names the reason of the last call, and only a lost connection comes back.
    [Fact]
    public void Runner_LimitThenLostConnection_SaysWhatIsWrongNow()
    {
        var sessions = new FakeSessions(FakeSessions.Of(new SessionStep(SessionStepKind.IntroductionUnit, Empty: false, null)))
            .Answer("start", Limited<SessionInfo>(TimeSpan.FromSeconds(1)))
            .Answer("start", CallOutcome<SessionInfo>.Failed());
        AddRunner(sessions);
        Services.AddSingleton(Slow);

        var view = Show<SessionRunnerView>(parameters => parameters.Add(p => p.BlockId, sessions.Session.BlockId));

        AssertExplained(view.Find(".connection-problem").TextContent, FeedbackTexts.Runner.StartFailed);
        view.WaitForAssertion(() => AssertLost(view.Find(".connection-problem").TextContent), Wait);
        view.WaitForAssertion(() => Assert.NotEmpty(view.FindAll("#runner-heading")), Wait);
        Assert.Contains(FeedbackTexts.Connection.BackOnline, view.Markup);
    }

    [Fact]
    public void Material_LimitThenLostConnection_SaysWhatIsWrongNow()
    {
        var time = new ManualTime();
        Services.AddSingleton<TimeProvider>(time);
        Services.AddSingleton<ILearningMaterial>(new FakeLearningMaterial()
            .Documents(Limited<IReadOnlyList<DocumentInfo>>(Pause))
            .Documents(CallOutcome<IReadOnlyList<DocumentInfo>>.Failed())
            .Documents(Document(DocumentStatus.Ready))
            .Topics(Photosynthesis));
        var page = Show<Topics>();
        AssertExplained(page.Find(".connection-problem").TextContent, FeedbackTexts.Material.LoadFailed);

        signal.Return();
        page.WaitForAssertion(() => AssertLost(page.Find(".connection-problem").TextContent), Wait);

        time.Advance(RefreshOnReturn.Quiet);
        signal.Return();
        page.WaitForAssertion(() => Assert.NotEmpty(page.FindAll(".topic-list")), Wait);
        Assert.Empty(page.FindAll(".connection-problem"));
    }

    [Fact]
    public void Material_LostConnectionThenLimit_SaysWhatIsWrongNow()
    {
        Services.AddSingleton(Slow);
        Services.AddSingleton<ILearningMaterial>(new FakeLearningMaterial()
            .Documents(Document(DocumentStatus.Analyzing))
            .Documents(CallOutcome<IReadOnlyList<DocumentInfo>>.Failed())
            .Documents(Limited<IReadOnlyList<DocumentInfo>>(TimeSpan.FromSeconds(1)))
            .Documents(Document(DocumentStatus.Ready))
            .Topics(Photosynthesis));
        var page = Show<Topics>();

        page.WaitForAssertion(() => AssertLost(page.Find(".connection-problem").TextContent), Wait);
        page.WaitForAssertion(() => AssertExplained(page.Find(".connection-problem").TextContent, FeedbackTexts.Material.LoadFailed), Wait);
        page.WaitForAssertion(() => Assert.NotEmpty(page.FindAll(".topic-list")), Wait);
        Assert.DoesNotContain(FeedbackTexts.Connection.BackOnline, page.Markup);
    }

    // The limit on return came with a long wait, a new analysis doesn't inherit it.
    [Fact]
    public void Material_NewAnalysis_DoesNotWaitForAnOldLimit()
    {
        var material = new FakeLearningMaterial()
            .Documents(Document(DocumentStatus.Failed))
            .Documents(Limited<IReadOnlyList<DocumentInfo>>(TimeSpan.FromMinutes(1)))
            .Documents(Document(DocumentStatus.Ready))
            .Topics()
            .Topics(Photosynthesis)
            .Retry(CallOutcome<DocumentInfo>.Ok(Document(DocumentStatus.Analyzing)));
        Services.AddSingleton<ILearningMaterial>(material);
        var page = Show<Topics>();
        signal.Return();
        page.WaitForAssertion(() => Assert.Equal(2, material.DocumentCalls), Wait);

        page.FindAll("button").First(button => button.TextContent.Contains(FeedbackTexts.Retry.Button, StringComparison.Ordinal)).Click();

        page.WaitForAssertion(() => Assert.NotEmpty(page.FindAll(".topic-list")), Wait);
    }

    // The choice stays, and sent again it goes to the same attempt.
    [Fact]
    public void Answer_BehindALimit_IsKept_AndCountsWhenSentAgain()
    {
        var quiz = new FakeQuiz()
            .Ask(new AskedQuestion(Attempt, Topic, Guid.NewGuid(), "Wo findet die Lichtreaktion statt?", ["Im Zellkern", "In den Thylakoiden"], 1))
            .Answer(Limited<GradedAnswer>(Pause))
            .Answer(new GradedAnswer(Attempt, 1, true, 1, "Thylakoide.", 0));
        Services.AddSingleton<TimeProvider>(new ManualTime());
        Services.AddQuietAnswerSync();
        Services.AddSingleton<IQuiz>(quiz);
        Services.AddSingleton<ILearningMaterial>(new FakeLearningMaterial().Topics(Photosynthesis));
        var page = Show<Practice>(parameters => parameters.Add(p => p.TopicId, Topic));
        page.Find("#option-1").Change("1");
        page.Find("form").Submit();

        AssertExplained(page.Find("form [role=alert]").TextContent, FeedbackTexts.Quiz.NotThrough);
        Assert.True(page.Find("#option-1").HasAttribute("checked"));

        page.Find("form").Submit();

        Assert.Equal([(Attempt, 1, 0), (Attempt, 1, 0)], quiz.Answered);
        Assert.NotNull(page.Find(".quiz-feedback"));
        Assert.Single(quiz.Asked);
    }

    [Fact]
    public void ShownPlans_StayOnReturn()
    {
        var today = new FakeTodayPlan()
            .Answer(new TodayPlan(Today, [new PlanBlock(Topic, 15, BlockKind.Learn)], Empty: null, MasteryAvailable: true, [], []))
            .Answer(Limited<TodayPlan>(Pause));
        var week = new FakeWeekPlan()
            .Answer(new WeekPlan([new PlanDay(Today, [new PlanBlock(Topic, 15, BlockKind.Learn)])], Empty: null, MasteryAvailable: true, [], []))
            .Answer(Limited<WeekPlan>(Pause));
        Services.AddQuietAnswerSync();
        Services.AddSingleton<ITodayPlan>(today);
        Services.AddSingleton<IWeekPlan>(week);
        Services.AddSingleton<ILearningGoals>(FakeLearningGoals.WithOne());
        Services.AddSingleton<ILearningMaterial>(new FakeLearningMaterial().Topics(Photosynthesis));
        var todayView = Show<TodayPlanView>();
        var weekView = Show<WeekPlanView>();

        signal.Return();

        todayView.WaitForAssertion(() => Assert.Equal((2, 2), (today.Calls, week.Calls)), Wait);
        Assert.NotEmpty(todayView.FindAll(".plan-block"));
        Assert.NotEmpty(weekView.FindAll(".week-day"));
        Assert.Empty(todayView.FindAll(".connection-problem"));
        Assert.Empty(weekView.FindAll(".connection-problem"));
    }

    // The pause is longer than the whole time it would wait for an answer.
    [Fact]
    public async Task AnswerSync_WaitsOutTheLimit_BeforeItCallsAnAnswerLate()
    {
        var answer = Guid.NewGuid();
        var progress = new FakeLearningProgress()
            .Answer(Limited<IReadOnlyList<TopicProgress>>(Pause))
            .Answer(new TopicProgress(Topic, 62, TopicState.Building, answer));
        var sync = new AnswerSync(progress, timing: new AnswerSyncTiming(TimeSpan.FromMilliseconds(5), TimeSpan.FromMilliseconds(50)));
        sync.Track(Topic, answer);

        Assert.True((await sync.WaitAsync(Xunit.TestContext.Current.CancellationToken)).Arrived);
        Assert.Equal(2, progress.Calls);
    }

    // #488: only the part a limit hit says so and loads again
    [Fact]
    public void CardList_SaysWhy_AndTheRetryBringsIt()
    {
        AddCards(new FakeCards()
            .Counts(Limited<IReadOnlyList<TopicCardCount>>(Pause))
            .Counts(new TopicCardCount(Topic, 1, 0, 0)));
        var page = Show<CardListView>();

        AssertExplained(page.Find(".card-list-status").TextContent, FeedbackTexts.CardList.LoadFailed);

        page.Find(".state-actions button").Click();

        Assert.Equal("Photosynthese", page.Find(".card-group .disclosure").TextContent.Trim());
        Assert.Empty(page.FindAll(".connection-problem"));
    }

    [Fact]
    public void CardsOfATopic_SayWhy_AndTheListStays()
    {
        AddCards(new FakeCards()
            .Counts(new TopicCardCount(Topic, 1, 0, 0))
            .Page(Limited<CardPage>(Pause))
            .Page(null, Card));
        var page = Show<CardListView>();
        page.Find(".card-group .disclosure").Click();

        AssertExplained(page.Find(".card-group [role=status]").TextContent, FeedbackTexts.CardList.TopicLoadFailed);
        Assert.Empty(page.FindAll(".card-list-status .connection-problem"));

        page.Find(".card-group .state-actions button").Click();

        Assert.Single(page.FindAll(".card-entry"));
        Assert.Empty(page.FindAll(".connection-problem"));
    }

    [Fact]
    public void LearningCards_SaysWhy_AndTheRetryBringsTheRound()
    {
        AddCards(new FakeCards().Today(Limited<TodaysCards>(Pause)).Today(0, Card));
        var page = Show<LearnCardsView>();

        AssertExplained(page.Find(".cards-status").TextContent, FeedbackTexts.LearnCards.LoadFailed);

        page.Find(".state-actions button").Click();

        Assert.Single(page.FindAll(".learn-card"));
        Assert.Empty(page.FindAll(".connection-problem"));
    }

    [Fact]
    public void Directory_SaysWhy_AndTheRetryBringsIt()
    {
        var directory = AddDirectory();
        var topics = directory.Topics;
        directory.Topics = Limited<IReadOnlyList<TopicInfo>>(Pause);
        var page = Show<TopicDirectoryView>();

        AssertExplained(page.Find(".directory-status").TextContent, FeedbackTexts.TopicDirectory.LoadFailed);

        directory.Topics = topics;
        page.Find(".state-actions button").Click();

        Assert.Single(page.FindAll(".topic-entry"));
        Assert.Empty(page.FindAll(".connection-problem"));
    }

    [Fact]
    public void Directory_KeepsItsTopics_WhenOnlyTheirStandingIsLimited()
    {
        var directory = AddDirectory();
        Services.AddSingleton<ILearningProgress>(new FakeLearningProgress()
            .Answer(Limited<IReadOnlyList<TopicProgress>>(Pause))
            .Answer(new TopicProgress(Topic, 62, TopicState.Building, null)));
        var page = Show<TopicDirectoryView>();

        AssertExplained(page.Find(".standings-status").TextContent, FeedbackTexts.Progress.LoadFailed);
        Assert.Single(page.FindAll(".topic-entry"));

        page.Find(".state-actions button").Click();

        Assert.Contains("62 %", page.Find(".topic-entry").TextContent);
        Assert.Empty(page.FindAll(".connection-problem"));
        Assert.Equal(1, directory.TopicCalls);
    }

    [Fact]
    public void TopicDetails_SayWhy_AndOnlyTheyLoadAgain()
    {
        var directory = AddDirectory().WithTerms(
            Topic,
            Limited<IReadOnlyList<KeyTermInfo>>(Pause),
            CallOutcome<IReadOnlyList<KeyTermInfo>>.Ok([new KeyTermInfo("Chlorophyll", "Farbstoff.")]));
        var page = Show<TopicDirectoryView>();
        page.Find(".topic-entry .disclosure").Click();

        AssertExplained(page.Find(".topic-panel [role=status]").TextContent, FeedbackTexts.TopicDirectory.DetailsFailed);

        page.Find(".topic-panel .state-actions button").Click();

        Assert.Equal("Chlorophyll", page.Find(".topic-terms dt").TextContent);
        Assert.Equal(1, directory.TopicCalls);
    }

    [Fact]
    public void HidingATopic_SaysWhy_AndCanBeTriedAgain()
    {
        AddDirectory();
        var entries = new FakeTopicEntries().Edit(Limited<TopicEdit>(Pause));
        Services.AddSingleton<ITopicEntries>(entries);
        var page = Show<TopicDirectoryView>();
        page.Find(".topic-entry .disclosure").Click();
        page.Find(".topic-hide").Click();

        AssertExplained(page.Find(".directory-edit-status").TextContent, FeedbackTexts.TopicEditing.NotThrough);
        Assert.Single(page.FindAll(".topic-entry"));

        page.Find(".directory-edit-actions button").Click();

        Assert.Equal([$"Hide {Topic}", $"Hide {Topic}"], entries.Changes);
        Assert.Empty(page.FindAll(".connection-problem"));
    }

    private static CardInfo Card { get; } =
        new(Attempt, Topic, CardText.Own("Frage"), CardText.Own("Antwort"), CardOrigins.Own);

    private FakeTopicDirectory AddDirectory()
    {
        var directory = new FakeTopicDirectory { Topics = CallOutcome<IReadOnlyList<TopicInfo>>.Ok([Photosynthesis]) };
        Services.AddSingleton<ITopicDirectory>(directory);
        Services.AddSingleton<ITopicEntries>(new FakeTopicEntries());
        Services.AddSingleton<ICards>(new FakeCards());
        Services.AddSingleton<ICardRequests>(new FakeCardRequests());
        return directory;
    }

    private void AddCards(FakeCards cards)
    {
        AddDirectory();
        Services.AddSingleton<ICards>(cards);
        Services.AddSingleton<ILearningMaterial>(new FakeLearningMaterial().Topics(Photosynthesis));
        Services.AddSingleton<ISources>(new FakeSources());
    }

    private void AddRunner(FakeSessions sessions)
    {
        Services.AddQuietAnswerSync();
        Services.AddSingleton<TimeProvider>(new ManualTime());
        Services.AddSingleton<ISessions>(sessions);
        Services.AddSingleton<ILearningMaterial>(new FakeLearningMaterial().Topics(Photosynthesis));
        Services.AddSingleton(new SummaryPolling(TimeSpan.FromMilliseconds(10), TimeSpan.FromSeconds(30)));
        Services.AddSingleton<ITopicSummaries>(new FakeTopicSummaries().OnRequest(
            new TopicSummary(Topic, SummaryLength.Standard, SummaryStatus.Ready, "Standardtext.", null, true, [])));
        Services.AddSingleton<ICheckQuestions>(new FakeCheckQuestions().Start(new CheckQuestions(Topic, false, [])));
        Services.AddSingleton<IBlockQuiz>(new FakeBlockQuiz());
        Services.AddSingleton<IQuiz>(new FakeQuiz());
        Services.AddSingleton<ISessionResults>(new FakeSessionResults());
    }

    private IRenderedComponent<T> Show<T>(Action<ComponentParameterCollectionBuilder<T>>? parameters = null)
        where T : IComponent
    {
        SetRendererInfo(new RendererInfo("WebAssembly", isInteractive: true));
        return Render(parameters);
    }

    private static void AssertExplained(string text, string title)
    {
        Assert.Contains(title, text);
        Assert.Contains(Sentence, text);
        Assert.DoesNotContain(FeedbackTexts.Connection.Advice, text);
    }

    private static void AssertLost(string text)
    {
        Assert.Contains(FeedbackTexts.Connection.Advice, text);
        Assert.DoesNotContain(Sentence, text);
    }

    private static CallOutcome<T> Limited<T>(TimeSpan pause) => new(CallResult.Limited, Messages: [Sentence], RetryAfter: pause);

    private static DocumentInfo Document(DocumentStatus status) =>
        new(Attempt, "Skript Bio", status, new DateTimeOffset(2026, 12, 22, 9, 0, 0, TimeSpan.Zero));
}