using Bunit;

using Edvaniq.Client.Core;
using Edvaniq.Client.UI.Feedback;
using Edvaniq.Client.UI.Pages;
using Edvaniq.Client.UI.Shell;

using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Client.UnitTests;

// #468: mastery and state per topic in the directory, exactly as LearningEngine says them
public sealed class TopicStandingTests : BunitContext
{
    private const string TraceId = "4bf92f3577b34da6a3ce929d0e0e4736";

    // polling runs on real time, a busy runner needs a while
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

    private static readonly AnswerSyncTiming Patient = new(TimeSpan.FromMilliseconds(5), TimeSpan.FromSeconds(30));
    private static readonly AnswerSyncTiming Fast = new(TimeSpan.FromMilliseconds(5), TimeSpan.FromMilliseconds(50));

    private static readonly RetryTiming Quick = RetryTiming.Default with { Interval = TimeSpan.FromMilliseconds(20) };

    private static readonly Guid Upper = Guid.Parse("5f0c4a3e-1b2d-4c5e-8f9a-0b1c2d3e4f50");
    private static readonly Guid Lower = Guid.Parse("6a1b2c3d-4e5f-4a6b-8c7d-9e0f1a2b3c4d");
    private static readonly Guid HiddenTopic = Guid.Parse("8c3d4e5f-6a7b-4c8d-9e0f-1a2b3c4d5e6f");
    private static readonly Guid Answer = Guid.Parse("0b6f7a1e-6a5d-4a8e-9a11-2b9f1c3d4e01");

    private readonly FakeTopicDirectory directory = new()
    {
        Topics = CallOutcome<IReadOnlyList<TopicInfo>>.Ok(
        [
            new(Upper, "Photosynthese", [new(Lower, "Lichtreaktion")]),
            new(HiddenTopic, "Zellatmung", [], Hidden: true),
        ]),
    };

    private readonly FakeLearningProgress progress = new();
    private readonly FakeTopicEntries entries = new();

    // The state is LearningEngine's even where the number alone would say something else.
    [Theory]
    [InlineData(70, TopicState.Weakness, "70 %, Schwäche")]
    [InlineData(20, TopicState.Secure, "20 %, sicher")]
    [InlineData(62, TopicState.Building, "62 %, im Aufbau")]
    [InlineData(0, TopicState.Weakness, "0 %, Schwäche")]
    [InlineData(100, TopicState.Secure, "100 %, sicher")]
    [InlineData(85, null, "85 %")]
    public void Topic_ShowsValueAndState_AsLearningEngineSaysThem(int mastery, TopicState? state, string text)
    {
        var page = RenderPage(progress.Answer(new TopicProgress(Upper, mastery, state, Answer)));

        Assert.Equal(text, Standing(page, "Photosynthese"));
        Assert.Equal($"{mastery}", page.Find(".topic-standing-fill").GetAttribute("width"));
        Assert.Equal("true", page.Find(".topic-standing-bar").GetAttribute("aria-hidden"));
    }

    // Rated low and introduced before any answer counted (#547)
    [Fact]
    public void WeaknessWithoutAnswers_ShowsValueAndState_AndNoReason()
    {
        var page = RenderPage(progress.Answer(new TopicProgress(Upper, 42, TopicState.Weakness, null)));

        Assert.Equal("42 %, Schwäche", Standing(page, "Photosynthese"));
    }

    // #455: even when LearningEngine still names it for a moment
    [Fact]
    public void HiddenWeakness_ShowsNoValueAndNoState()
    {
        var page = RenderPage(progress.Answer(
            new TopicProgress(HiddenTopic, 10, TopicState.Weakness, Answer), new TopicProgress(Upper, 62, TopicState.Building, Answer)));

        page.Find(".directory-hidden h2 button").Click();

        Assert.False(Toggle(page, "Zellatmung").HasAttribute("aria-describedby"));
        Assert.Equal("62 %, im Aufbau", Assert.Single(page.FindAll(".topic-standing")).TextContent.Trim());
    }

    [Fact]
    public void NewTopic_ShowsOnlyTheWord()
    {
        var page = RenderPage(progress.Answer(new TopicProgress(Upper, 50, TopicState.New, null)));

        Assert.Equal("neu", Standing(page, "Photosynthese"));
        Assert.Empty(page.FindAll(".topic-standing-bar"));
    }

    [Fact]
    public void BothLevels_ShowTheirOwnValue_WithOneCall()
    {
        var page = RenderPage(progress.Answer(
            new TopicProgress(Upper, 90, TopicState.Secure, Answer), new TopicProgress(Lower, 30, TopicState.Weakness, Answer)));

        Toggle(page, "Photosynthese").Click();

        Assert.Equal("90 %, sicher", Standing(page, "Photosynthese"));
        Assert.Equal("30 %, Schwäche", Standing(page, "Lichtreaktion"));
        Assert.Equal(1, progress.Calls);
    }

    [Fact]
    public void TopicLearningEngineDoesNotList_ShowsNothing()
    {
        var page = RenderPage(progress);

        Assert.Empty(page.FindAll(".topic-standing"));
        Assert.All(page.FindAll(".topic-entry button.disclosure"), toggle => Assert.False(toggle.HasAttribute("aria-describedby")));
        Assert.Equal("", page.Find(".standings-status").TextContent.Trim());
    }

    [Fact]
    public void LearningEngineDown_KeepsTheTopics_AndTriesOnlyTheStandingAgain()
    {
        progress
            .Answer(CallOutcome<IReadOnlyList<TopicProgress>>.Failed(TraceId))
            .Answer(new TopicProgress(Upper, 62, TopicState.Building, Answer));
        var page = RenderPage(progress);

        var status = page.Find(".standings-status[role=status]").TextContent;
        Assert.Contains(FeedbackTexts.Progress.LoadFailed, status);
        Assert.Contains(FeedbackTexts.Progress.TopicsStillThere, status);
        Assert.Contains(TraceId, status);
        Assert.Empty(page.FindAll("[role=status] button"));
        Assert.NotNull(Toggle(page, "Photosynthese"));
        Assert.NotNull(page.Find("#topic-add-toggle"));

        page.Find(".state-actions button").Click();

        Assert.Equal("62 %, im Aufbau", Standing(page, "Photosynthese"));
        Assert.Empty(page.FindAll(".state-actions button"));
        Assert.Equal(1, directory.TopicCalls);
        Assert.Equal(2, progress.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SignedOut_LeavesItToTheShell(bool answerOnItsWay)
    {
        progress.Answer(CallOutcome<IReadOnlyList<TopicProgress>>.SignedOut);
        var page = RenderPage(progress, answerOnItsWay ? Pending(progress, Patient) : null);

        Assert.Equal("", page.Find(".standings-status").TextContent.Trim());
        Assert.Empty(page.FindAll(".state-actions"));
    }

    [Fact]
    public void AnswerOnItsWay_ShowsTheHint_NotTheOldValue()
    {
        var arrived = false;
        var gate = new GatedProgress(() => arrived);
        var page = RenderPage(gate, Pending(gate, Patient));

        page.WaitForAssertion(() => Assert.Contains(FeedbackTexts.Progress.Updating, page.Find(".standings-status").TextContent), Wait);
        Assert.Empty(page.FindAll(".topic-standing"));
        var contradictions = 0;
        page.OnMarkupUpdated += (_, _) =>
        {
            if (page.Markup.Contains("62 %", StringComparison.Ordinal) && page.Markup.Contains(FeedbackTexts.Progress.Updating, StringComparison.Ordinal))
            {
                Interlocked.Increment(ref contradictions);
            }
        };

        Volatile.Write(ref arrived, true);

        page.WaitForAssertion(() => Assert.Equal("62 %, im Aufbau", Standing(page, "Photosynthese")), Wait);
        Assert.Equal("", page.Find(".standings-status").TextContent.Trim());
        Assert.Equal(0, Volatile.Read(ref contradictions));
    }

    [Fact]
    public void AnswerTooLate_SaysSo_StopsAsking_AndChecksAgain()
    {
        var arrived = false;
        var gate = new GatedProgress(() => arrived);
        var page = RenderPage(gate, Pending(gate, Fast));

        page.WaitForAssertion(() => Assert.Contains(FeedbackTexts.Progress.Late, page.Find(".standings-status").TextContent), Wait);
        var calls = gate.Calls;
        Thread.Sleep(100);
        Assert.Equal(calls, gate.Calls);

        Volatile.Write(ref arrived, true);
        var check = page.Find(".state-actions button");
        Assert.Equal(FeedbackTexts.Progress.Check, check.TextContent);
        check.Click();

        page.WaitForAssertion(() => Assert.Equal("62 %, im Aufbau", Standing(page, "Photosynthese")), Wait);
    }

    [Fact]
    public async Task LeavingThePage_StopsAsking()
    {
        var gate = new GatedProgress(() => false);
        RenderPage(gate, Pending(gate, Patient));
        Assert.True(SpinWait.SpinUntil(() => gate.Calls > 1, Wait));

        await DisposeComponentsAsync();
        await Task.Delay(50, Xunit.TestContext.Current.CancellationToken);
        var calls = gate.Calls;
        await Task.Delay(100, Xunit.TestContext.Current.CancellationToken);

        Assert.Equal(calls, gate.Calls);
    }

    // #470: LearningEngine hears of the change a moment later
    [Fact]
    public void ShownAgain_GetsItsStanding_OnTheSecondTry_AndTheOthersStay()
    {
        progress
            .Answer(new TopicProgress(Upper, 62, TopicState.Building, Answer))
            .Answer()
            .Answer(new TopicProgress(HiddenTopic, 85, TopicState.Secure, Answer));
        var page = RenderPage(progress, timing: Quick);

        ShowAgain(page, "Zellatmung");

        page.WaitForAssertion(() => Assert.Equal("85 %, sicher", Standing(page, "Zellatmung")), Wait);
        Assert.Equal("62 %, im Aufbau", Standing(page, "Photosynthese"));
        Assert.Equal("", page.Find(".standings-status").TextContent.Trim());
        Assert.Equal(3, progress.Calls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ShownAgain_WithoutAStanding_StopsAfterThreeTries_AndSaysNothing(bool reachable)
    {
        progress
            .Answer(new TopicProgress(Upper, 62, TopicState.Building, Answer))
            .Answer(reachable ? CallOutcome<IReadOnlyList<TopicProgress>>.Ok([]) : CallOutcome<IReadOnlyList<TopicProgress>>.Failed(TraceId));
        var page = RenderPage(progress, timing: Quick);

        ShowAgain(page, "Zellatmung");

        Assert.True(SpinWait.SpinUntil(() => progress.Calls == 4, Wait));
        Thread.Sleep(200);
        Assert.Equal(4, progress.Calls);
        Assert.False(Toggle(page, "Zellatmung").HasAttribute("aria-describedby"));
        Assert.Equal("62 %, im Aufbau", Standing(page, "Photosynthese"));
        Assert.Equal("", page.Find(".standings-status").TextContent.Trim());
    }

    [Fact]
    public void ShownAgain_AtALimit_WaitsAsLongAsItSays()
    {
        progress
            .Answer()
            .Answer(new CallOutcome<IReadOnlyList<TopicProgress>>(CallResult.Limited, RetryAfter: TimeSpan.FromSeconds(1)))
            .Answer(new TopicProgress(HiddenTopic, 85, TopicState.Secure, Answer));
        var page = RenderPage(progress, timing: Quick);

        ShowAgain(page, "Zellatmung");
        Thread.Sleep(300);

        Assert.Equal(2, progress.Calls);
        Assert.Equal("", page.Find(".standings-status").TextContent.Trim());
        page.WaitForAssertion(() => Assert.Equal("85 %, sicher", Standing(page, "Zellatmung")), Wait);
    }

    [Fact]
    public void SubtopicShownAgain_HasItsStanding_OnceItsTopicOpens()
    {
        directory.Topics = CallOutcome<IReadOnlyList<TopicInfo>>.Ok([new(Upper, "Photosynthese", [new(Lower, "Lichtreaktion", Hidden: true)])]);
        progress.Answer().Answer().Answer(new TopicProgress(Lower, 30, TopicState.Weakness, Answer));
        var page = RenderPage(progress, timing: Quick);

        ShowAgain(page, "Lichtreaktion");
        Assert.True(SpinWait.SpinUntil(() => progress.Calls == 3, Wait));
        Toggle(page, "Photosynthese").Click();

        page.WaitForAssertion(() => Assert.Equal("30 %, Schwäche", Standing(page, "Lichtreaktion")), Wait);
    }

    // One call for the first, then three more for both
    [Fact]
    public void TwoShownAgain_ShareOneLoop()
    {
        directory.Topics = CallOutcome<IReadOnlyList<TopicInfo>>.Ok(
            [new(HiddenTopic, "Zellatmung", [], Hidden: true), new(Upper, "Photosynthese", [], Hidden: true)]);
        var page = RenderPage(progress, timing: Quick with { Interval = TimeSpan.FromMilliseconds(500) });

        ShowAgain(page, "Zellatmung");
        ShowAgain(page, "Photosynthese");

        Assert.Equal(2, progress.Calls);
        Assert.True(SpinWait.SpinUntil(() => progress.Calls == 5, Wait));
        Thread.Sleep(1500);
        Assert.Equal(5, progress.Calls);
    }

    [Fact]
    public async Task LeavingThePage_StopsAskingForTheOneShownAgain()
    {
        var page = RenderPage(progress, timing: Quick with { Interval = TimeSpan.FromMilliseconds(300) });
        ShowAgain(page, "Zellatmung");
        Assert.Equal(2, progress.Calls);

        await DisposeComponentsAsync();
        await Task.Delay(600, Xunit.TestContext.Current.CancellationToken);

        Assert.Equal(2, progress.Calls);
    }

    private static AnswerSync Pending(ILearningProgress progress, AnswerSyncTiming timing)
    {
        var sync = new AnswerSync(progress, timing: timing);
        sync.Track(Upper, Answer);
        return sync;
    }

    private IRenderedComponent<TopicDirectory> RenderPage(ILearningProgress learning, AnswerSync? sync = null, RetryTiming? timing = null)
    {
        entries.OnChange = (_, id) => directory.Topics = CallOutcome<IReadOnlyList<TopicInfo>>.Ok(
        [
            .. directory.Topics.Value!.Select(topic => topic with
            {
                Hidden = topic.Hidden && topic.Id != id,
                Subtopics = [.. topic.Subtopics.Select(subtopic => subtopic with { Hidden = subtopic.Hidden && subtopic.Id != id })],
            }),
        ]);
        Services.AddSingleton(timing ?? RetryTiming.Default);
        Services.AddSingleton<ITopicDirectory>(directory);
        Services.AddSingleton<ITopicEntries>(entries);
        Services.AddSingleton<ICards>(new FakeCards());
        Services.AddSingleton<ICardRequests>(new FakeCardRequests());
        Services.AddSingleton<ILearningGoals>(new FakeLearningGoals());
        Services.AddSingleton(learning);
        Services.AddSingleton(sync ?? new AnswerSync(learning));
        JSInterop.Mode = JSRuntimeMode.Loose;
        SetRendererInfo(new RendererInfo("WebAssembly", isInteractive: true));
        return Render<TopicDirectory>();
    }

    private static void ShowAgain(IRenderedComponent<TopicDirectory> page, string name)
    {
        var hidden = page.Find(".directory-hidden h2 button");
        if (hidden.GetAttribute("aria-expanded") == "false")
        {
            hidden.Click();
        }

        Toggle(page, name).Click();
        page.Find($"#{Toggle(page, name).GetAttribute("aria-controls")} .topic-show").Click();
    }

    // Through the description of the button, the way a screen reader gets it.
    private static string Standing(IRenderedComponent<TopicDirectory> page, string name) =>
        page.Find($"#{Toggle(page, name).GetAttribute("aria-describedby")}").TextContent;

    private static AngleSharp.Dom.IElement Toggle(IRenderedComponent<TopicDirectory> page, string name) =>
        page.FindAll("button.disclosure").Single(button => button.TextContent.Trim() == name);

    private sealed class GatedProgress(Func<bool> arrived) : ILearningProgress
    {
        private int calls;

        public int Calls => Volatile.Read(ref calls);

        public Task<CallOutcome<IReadOnlyList<TopicProgress>>> ListAsync(CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref calls);
            return Task.FromResult(CallOutcome<IReadOnlyList<TopicProgress>>.Ok(
                [arrived() ? new(Upper, 62, TopicState.Building, Answer) : new(Upper, 50, TopicState.Building, null)]));
        }
    }
}