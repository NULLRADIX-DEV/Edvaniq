using Bunit;

using Edvaniq.Client.Core;
using Edvaniq.Client.UI.Feedback;
using Edvaniq.Client.UI.Pages;
using Edvaniq.Client.UI.Shell;

using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Client.UnitTests;

// #454: the weaknesses on Home, as LearningEngine names them
public sealed class WeaknessListTests : BunitContext
{
    private const string TraceId = "4bf92f3577b34da6a3ce929d0e0e4736";

    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);
    private static readonly AnswerSyncTiming Fast = new(TimeSpan.FromMilliseconds(1), TimeSpan.Zero);

    private static readonly Guid Upper = Guid.Parse("5f0c4a3e-1b2d-4c5e-8f9a-0b1c2d3e4f50");
    private static readonly Guid Lower = Guid.Parse("6a1b2c3d-4e5f-4a6b-8c7d-9e0f1a2b3c4d");
    private static readonly Guid Third = Guid.Parse("7b2c3d4e-5f6a-4b7c-9d8e-0f1a2b3c4d5e");
    private static readonly Guid Fourth = Guid.Parse("8c3d4e5f-6a7b-4c8d-9e0f-1a2b3c4d5e6f");
    private static readonly Guid Answer = Guid.Parse("0b6f7a1e-6a5d-4a8e-9a11-2b9f1c3d4e01");

    private static readonly TopicInfo[] Topics =
    [
        new(Upper, "Photosynthese", [new(Lower, "Lichtreaktion")]),
        new(Third, "Zellatmung", []),
        new(Fourth, "Zellteilung", []),
    ];

    private readonly FakeLearningProgress progress = new();
    private readonly FakeLearningMaterial material = new();
    private readonly FakeReturnSignal signal = new();

    // A39: mostly wrong answers lately make a weakness above 50 % too
    [Fact]
    public void Weaknesses_ShowAsText_LowestFirst_WithoutTheOthers()
    {
        progress.Answer(
            Progress(Upper, 70, TopicState.Weakness), Progress(Lower, 30, TopicState.Weakness),
            Progress(Third, 20, TopicState.Secure), Progress(Fourth, 10, TopicState.New));
        var page = RenderList();

        Assert.Equal(["Lichtreaktion"], Names(page));
        page.Find(".weakness-more").Click();

        Assert.Equal(["Lichtreaktion", "Photosynthese"], Names(page));
        Assert.Equal(["30 %, Schwäche", "70 %, Schwäche"], page.FindAll(".weakness-link")
            .Select(link => page.Find($"#{link.GetAttribute("aria-describedby")}").TextContent));
        Assert.Equal(FeedbackTexts.Weaknesses.Heading, page.Find("h2").TextContent);
        Assert.Contains(FeedbackTexts.Weaknesses.Intro, page.Markup);
        Assert.Equal((1, 1), (progress.Calls, material.TopicCalls));
    }

    // Rated low and introduced before any answer counted (#547), so no word about wrong answers
    [Fact]
    public void WeaknessWithoutAnswers_ShowsLikeAnyOther_AndNamesNoReason()
    {
        var page = RenderList(Progress(Lower, 42, TopicState.Weakness));

        Assert.Equal("Lichtreaktion42 %, SchwächeÜben zu „Lichtreaktion“", string.Concat(page.Find(".weakness").TextContent.Split('\n').Select(line => line.Trim())));
        Assert.Equal(FeedbackTexts.Weaknesses.Intro, page.Find(".weaknesses > p").TextContent);
    }

    [Fact]
    public void Weakness_LeadsToItsTopic_AndToPractice()
    {
        var page = RenderList(Progress(Lower, 30, TopicState.Weakness));

        Assert.Equal($"themen/verzeichnis?thema={Lower:D}", page.Find(".weakness-link").GetAttribute("href"));
        var practice = page.Find(".practice-link");
        Assert.Equal($"themen/{Lower:D}/ueben", practice.GetAttribute("href"));
        Assert.Equal("Üben zu „Lichtreaktion“", practice.TextContent);
    }

    [Fact]
    public void MoreThanOne_OpenInPlace_AndCloseAgain()
    {
        var page = RenderList([.. new[] { Upper, Lower, Third, Fourth }.Select((id, index) => Progress(id, 10 + index, TopicState.Weakness))]);
        Assert.Equal(["Photosynthese"], Names(page));
        Assert.Equal("Weitere anzeigen (3)", page.Find(".weakness-more").TextContent);

        page.Find(".weakness-more").Click();

        Assert.Equal(["Photosynthese", "Lichtreaktion", "Zellatmung", "Zellteilung"], Names(page));
        JSInterop.VerifyFocusAsyncInvoke();
        Assert.Equal(FeedbackTexts.Weaknesses.Less, page.Find(".weakness-more").TextContent);

        page.Find(".weakness-more").Click();

        Assert.Equal(["Photosynthese"], Names(page));
        JSInterop.VerifyFocusAsyncInvoke();
        Assert.Equal((1, 1), (progress.Calls, material.TopicCalls));
    }

    [Theory]
    [InlineData(TopicState.Building)]
    [InlineData(TopicState.Secure)]
    public void LearnedWithoutAWeakness_IsPraised(TopicState state)
    {
        var page = RenderList(Progress(Upper, 85, state), Progress(Lower, 50, TopicState.New));

        Assert.Equal(FeedbackTexts.Weaknesses.None, Status(page));
        Assert.Equal(FeedbackTexts.Weaknesses.Heading, page.Find("h2").TextContent);
        Assert.Equal(0, material.TopicCalls);
    }

    [Fact]
    public void OnlyNewTopics_SayWhatComes_WithoutPraise()
    {
        var page = RenderList(Progress(Upper, 50, TopicState.New), Progress(Lower, 50, TopicState.New));

        Assert.Equal(FeedbackTexts.Weaknesses.NotYet, Status(page));
    }

    [Fact]
    public void WithoutTopics_NothingShows() => AssertNothing(RenderList());

    [Fact]
    public void UnknownState_GetsNoPraise() =>
        AssertNothing(RenderList(Progress(Upper, 85, TopicState.Secure), Progress(Lower, 40, null)));

    // a topic hidden or gone a moment ago
    [Fact]
    public void WeaknessWithoutAName_GetsNoPraise() =>
        AssertNothing(RenderList(Progress(Guid.NewGuid(), 30, TopicState.Weakness), Progress(Upper, 85, TopicState.Secure)));

    // #455: hidden in Knowledge, LearningEngine may still name it for a moment
    [Fact]
    public void HiddenWeakness_IsLeftOut_TheOthersStay()
    {
        var page = RenderList(Progress(Guid.NewGuid(), 10, TopicState.Weakness), Progress(Upper, 30, TopicState.Weakness));

        Assert.Equal(["Photosynthese"], Names(page));
        Assert.Empty(page.FindAll(".weakness-more"));
    }

    [Fact]
    public void AnswerOnItsWay_GetsNoPraise()
    {
        progress.Answer(Progress(Upper, 85, TopicState.Secure));
        var page = RenderList(sync: Pending());

        page.WaitForAssertion(() => Assert.Contains(FeedbackTexts.Progress.Late, page.Find(".standings-status").TextContent), Wait);
        Assert.Equal("", Status(page));
        Assert.Empty(page.FindAll("h2"));
    }

    [Fact]
    public void AnswerOnItsWay_KeepsKnownWeaknesses_WithTheHint()
    {
        progress.Answer(Progress(Upper, 30, TopicState.Weakness));
        var page = RenderList(sync: Pending());

        page.WaitForAssertion(() => Assert.Equal(["Photosynthese"], Names(page)), Wait);
        Assert.Contains(FeedbackTexts.Progress.Late, page.Find(".standings-status").TextContent);
    }

    [Fact]
    public void LearningEngineDown_SaysSo_WithoutPraise_AndTriesAgain()
    {
        progress.Answer(CallOutcome<IReadOnlyList<TopicProgress>>.Failed(TraceId)).Answer(Progress(Upper, 30, TopicState.Weakness));
        var page = RenderList();

        var status = page.Find(".standings-status").TextContent;
        Assert.Contains(FeedbackTexts.Progress.LoadFailed, status);
        Assert.Contains(TraceId, status);
        Assert.DoesNotContain(FeedbackTexts.Progress.TopicsStillThere, status);
        Assert.Equal("", Status(page));
        Assert.Empty(page.FindAll("h2"));

        page.Find(".state-actions button").Click();

        Assert.Equal(["Photosynthese"], Names(page));
        Assert.Empty(page.FindAll(".connection-problem, .state-actions"));
    }

    [Fact]
    public void NamesMissing_SaysSo_WithoutPraise_AndTriesOnlyThemAgain()
    {
        material.Topics(CallOutcome<IReadOnlyList<TopicInfo>>.Failed(TraceId));
        var page = RenderList(Progress(Upper, 30, TopicState.Weakness), Progress(Lower, 85, TopicState.Secure));

        Assert.Contains(FeedbackTexts.Progress.LoadFailed, Status(page));
        Assert.Contains(TraceId, Status(page));
        Assert.DoesNotContain(FeedbackTexts.Weaknesses.None, page.Markup);
        Assert.Empty(page.FindAll("h2"));

        page.Find(".state-actions button").Click();

        Assert.Equal(["Photosynthese"], Names(page));
        Assert.Empty(page.FindAll(".connection-problem, .state-actions"));
        Assert.Equal((1, 2), (progress.Calls, material.TopicCalls));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Limit_SaysItsSentence_WithoutPraise(bool atTheMastery)
    {
        const string Sentence = "Warte einen Moment.";
        progress.Answer(atTheMastery
            ? new CallOutcome<IReadOnlyList<TopicProgress>>(CallResult.Limited, Messages: [Sentence])
            : CallOutcome<IReadOnlyList<TopicProgress>>.Ok([Progress(Upper, 30, TopicState.Weakness)]));
        material.Topics(new CallOutcome<IReadOnlyList<TopicInfo>>(CallResult.Limited, Messages: [Sentence]));
        var page = RenderList();

        Assert.Contains(Sentence, page.Find(".connection-problem").TextContent);
        Assert.Single(page.FindAll(".state-actions button"));
        Assert.Empty(page.FindAll("h2"));
        Assert.DoesNotContain(FeedbackTexts.Weaknesses.None, page.Markup);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SignedOut_LeavesItToTheShell(bool atTheMastery)
    {
        if (atTheMastery)
        {
            progress.Answer(CallOutcome<IReadOnlyList<TopicProgress>>.SignedOut);
        }
        else
        {
            progress.Answer(Progress(Upper, 30, TopicState.Weakness));
            material.Topics(CallOutcome<IReadOnlyList<TopicInfo>>.SignedOut);
        }

        AssertNothing(RenderList());
    }

    // a topic practised or hidden elsewhere
    [Fact]
    public void Return_ReplacesTheList()
    {
        progress.Answer(Progress(Upper, 30, TopicState.Weakness), Progress(Third, 40, TopicState.Weakness))
            .Answer(Progress(Lower, 20, TopicState.Weakness), Progress(Upper, 85, TopicState.Secure));
        var page = RenderList();
        page.Find(".weakness-more").Click();
        Assert.Equal(["Photosynthese", "Zellatmung"], Names(page));

        signal.Return();

        page.WaitForAssertion(() => Assert.Equal(["Lichtreaktion"], Names(page)), Wait);
        Assert.Equal(2, progress.Calls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Return_ThatFails_KeepsTheList(bool atTheMastery)
    {
        var weak = CallOutcome<IReadOnlyList<TopicProgress>>.Ok([Progress(Upper, 30, TopicState.Weakness)]);
        progress.Answer(weak).Answer(atTheMastery ? CallOutcome<IReadOnlyList<TopicProgress>>.Failed() : weak);
        material.Topics(Topics).Topics(CallOutcome<IReadOnlyList<TopicInfo>>.Failed());
        AddServices(null);
        var page = Render<WeaknessList>();

        signal.Return();

        page.WaitForAssertion(() => Assert.Equal((2, atTheMastery ? 1 : 2), (progress.Calls, material.TopicCalls)), Wait);
        Assert.Equal(["Photosynthese"], Names(page));
        Assert.Empty(page.FindAll(".connection-problem"));
    }

    // The plan and its button stay as they are, the list comes after them.
    [Fact]
    public void Home_KeepsThePlan_WithoutLearningEngine()
    {
        progress.Answer(CallOutcome<IReadOnlyList<TopicProgress>>.Failed()).Answer(Progress(Upper, 30, TopicState.Weakness));
        material.Topics(Topics);
        var block = Guid.NewGuid();
        Services.AddSingleton<ITodayPlan>(new FakeTodayPlan().Answer(new TodayPlan(
            new DateOnly(2026, 11, 11), [new PlanBlock(Third, 15, BlockKind.Learn, Id: block)], null, true, [], [], DailyGoal: DailyGoal.Open, NextBlockId: block)));
        Services.AddSingleton<ILearningGoals>(new FakeLearningGoals());
        Services.AddSingleton<ICards>(new FakeCards());
        Services.AddSingleton<IHomeStatistics>(new FakeHomeStatistics());
        AddServices(null);
        AddAuthorization().SetAuthorized("Lernfuchs");
        SetRendererInfo(new RendererInfo("WebAssembly", isInteractive: true));

        var page = Render<Home>();

        Assert.Single(page.FindAll(".plan-block"));
        Assert.Single(page.FindAll(".plan .learn-now-button"));
        Assert.Empty(page.FindAll(".plan .connection-problem"));
        Assert.Single(page.FindAll(".weaknesses .connection-problem"));

        page.Find(".weaknesses .state-actions button").Click();

        Assert.Equal(["learn-now-button", "weakness-link"], page.FindAll(".learn-now-button, .weakness-link").Select(link => link.ClassList.Last()));
    }

    private static TopicProgress Progress(Guid id, int mastery, TopicState? state) => new(id, mastery, state, null);

    private AnswerSync Pending()
    {
        var sync = new AnswerSync(progress, timing: Fast);
        sync.Track(Upper, Answer);
        return sync;
    }

    private IRenderedComponent<WeaknessList> RenderList(params TopicProgress[] topics)
    {
        if (topics.Length > 0)
        {
            progress.Answer(topics);
        }

        return RenderList(sync: null);
    }

    private IRenderedComponent<WeaknessList> RenderList(AnswerSync? sync)
    {
        material.Topics(Topics);
        AddServices(sync);
        return Render<WeaknessList>();
    }

    private void AddServices(AnswerSync? sync)
    {
        JSInterop.AllowFocusRescue();
        Services.AddSingleton<IReturnSignal>(signal);
        Services.AddSingleton<ILearningProgress>(progress);
        Services.AddSingleton<ILearningMaterial>(material);
        Services.AddSingleton(sync ?? new AnswerSync(progress));
    }

    private static List<string> Names(IRenderedComponent<WeaknessList> page) =>
        [.. page.FindAll(".weakness-link").Select(link => link.TextContent)];

    private static string Status(IRenderedComponent<WeaknessList> page) => page.Find(".weaknesses-status[role=status]").TextContent.Trim();

    // no heading and no named section either
    private static void AssertNothing(IRenderedComponent<WeaknessList> page)
    {
        Assert.Equal("", page.Find("section").TextContent.Trim());
        Assert.False(page.Find("section").HasAttribute("aria-labelledby"));
        Assert.Empty(page.FindAll("h2, a, button"));
    }
}