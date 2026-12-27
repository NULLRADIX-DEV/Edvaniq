using Bunit;

using Edvaniq.Client.Core;
using Edvaniq.Client.UI.Feedback;
using Edvaniq.Client.UI.Pages;
using Edvaniq.Client.UI.Shell;

using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Client.UnitTests;

// #567: study time, answers and topics on Home (A52 to A54)
public sealed class HomeNumbersTests : BunitContext
{
    private const string TraceId = "4bf92f3577b34da6a3ce929d0e0e4736";

    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);
    private static readonly StudyTime Time = new(1500, 7800);
    private const string TimeLine = "Lernzeit: heute 25 Min., Woche 2 Std. 10 Min.";

    private static readonly Guid Cell = Guid.Parse("5f0c4a3e-1b2d-4c5e-8f9a-0b1c2d3e4f50");
    private static readonly Guid Light = Guid.Parse("6a1b2c3d-4e5f-4a6b-8c7d-9e0f1a2b3c4d");
    private static readonly Guid Breath = Guid.Parse("7b2c3d4e-5f6a-4b7c-9d8e-0f1a2b3c4d5e");
    private static readonly Guid Genes = Guid.Parse("8c3d4e5f-6a7b-4c8d-9e0f-1a2b3c4d5e6f");

    private static readonly TopicInfo[] Topics =
        [new(Cell, "Zelle", [new(Light, "Lichtreaktion")]), new(Breath, "Zellatmung", []), new(Genes, "Genetik", [])];

    private static readonly LearningNumbers Learning = new(
        10,
        70,
        [Topic(Cell, 90, TopicState.Secure), Topic(Light, 85, TopicState.Secure)],
        [Topic(Breath, 30, TopicState.Weakness), Topic(Genes, 55, TopicState.Building)]);

    private readonly FakeHomeStatistics statistics = new();
    private readonly FakeLearningMaterial material = new();
    private readonly FakeLearningProgress progress = new();
    private readonly FakeReturnSignal signal = new();
    private readonly AnswerSync sync;

    public HomeNumbersTests()
    {
        sync = new AnswerSync(progress);
        JSInterop.AllowFocusRescue();
        Services.AddSingleton<IHomeStatistics>(statistics);
        Services.AddSingleton<ILearningMaterial>(material);
        Services.AddSingleton<IReturnSignal>(signal);
        Services.AddSingleton(sync);
    }

    [Fact]
    public void StudyTime_ShowsAtOnce_TheRestOpensInPlace()
    {
        material.Topics(Topics);
        var page = RenderNumbers(Time, Learning);

        Assert.Equal(TimeLine, Shown(page));
        Assert.Equal("Lernzeit: heute 25 Minuten, Woche 2 Stunden 10 Minuten", Spoken(page));
        Assert.Equal(("false", FeedbackTexts.Numbers.More), (Toggle(page).GetAttribute("aria-expanded"), Toggle(page).TextContent.Trim()));
        Assert.True(IsFolded(page));
        Assert.Empty(page.FindAll("dl, .number-topic"));
        Assert.Equal(0, material.TopicCalls);

        Toggle(page).Click();

        Assert.Equal(("true", FeedbackTexts.Numbers.Less), (Toggle(page).GetAttribute("aria-expanded"), Toggle(page).TextContent.Trim()));
        Assert.False(IsFolded(page));
        Assert.Equal([FeedbackTexts.Numbers.Answered, FeedbackTexts.Numbers.Accuracy], page.FindAll("dt").Select(label => label.TextContent));
        Assert.Equal(["10", "70 %"], Values(page));
        Assert.Equal(FeedbackTexts.Numbers.Span, page.Find(".numbers-span").TextContent);
        Assert.Equal([FeedbackTexts.Numbers.Strongest, FeedbackTexts.Numbers.Weakest], page.FindAll("h3").Select(title => title.TextContent));
        Assert.Equal(["Zelle", "Lichtreaktion"], Names(page, "strongest"));
        Assert.Equal(["Zellatmung", "Genetik"], Names(page, "weakest"));
        Assert.Equal($"themen/verzeichnis?thema={Cell:D}", page.Find(".number-topic-link").GetAttribute("href"));
        Assert.Equal(["90 %, sicher", "85 %, sicher", "30 %, Schwäche", "55 %, im Aufbau"], page.FindAll(".number-topic-link")
            .Select(link => page.Find($"#{link.GetAttribute("aria-describedby")}").TextContent));
        Assert.Equal(["Üben zu „Zellatmung“", "Üben zu „Genetik“"], page.FindAll(".practice-link").Select(link => link.TextContent));

        Toggle(page).Click();
        Assert.True(IsFolded(page));
        Toggle(page).Click();

        Assert.Equal(1, material.TopicCalls);
    }

    [Theory]
    [InlineData(0, "0 Min.", "0 Minuten")]
    [InlineData(59, "unter 1 Min.", "unter 1 Minute")]
    [InlineData(60, "1 Min.", "1 Minute")]
    [InlineData(3599, "59 Min.", "59 Minuten")]
    [InlineData(3660, "1 Std. 1 Min.", "1 Stunde 1 Minute")]
    [InlineData(90000, "25 Std. 0 Min.", "25 Stunden 0 Minuten")]
    public void StudyTime_ReadsInHoursAndMinutes(int seconds, string shown, string spoken)
    {
        var page = RenderNumbers(new StudyTime(seconds, 90000), Learning);

        Assert.Equal($"Lernzeit: heute {shown}, Woche 25 Std. 0 Min.", Shown(page));
        Assert.Equal($"Lernzeit: heute {spoken}, Woche 25 Stunden 0 Minuten", Spoken(page));
    }

    // A bad day gets the same plain numbers as a good one
    [Fact]
    public void LowNumbers_GetNoComment()
    {
        var page = RenderNumbers(new StudyTime(0, 600), Learning with { AccuracyPercent = 0 });

        Toggle(page).Click();

        Assert.Equal("Lernzeit: heute 0 Min., Woche 10 Min.", Shown(page));
        Assert.Equal(["10", "0 %"], Values(page));
        Assert.Equal("", Status(page));
    }

    [Fact]
    public void NothingLearned_SaysHowTheNumbersComeAbout()
    {
        var page = RenderNumbers(new StudyTime(0, 0), new LearningNumbers(0, null, [], []));

        Assert.Equal(FeedbackTexts.Numbers.Empty, page.Find(".numbers-empty").TextContent);
        Assert.Empty(page.FindAll(".numbers-time, dl, button"));
        Assert.True(IsFolded(page));
    }

    [Fact]
    public void WithoutAnswers_TheStudyTimeShows_AndWhatComesOpens()
    {
        var page = RenderNumbers(Time, new LearningNumbers(0, null, [], []));

        Assert.Equal(TimeLine, Shown(page));
        Assert.Empty(page.FindAll(".numbers-none"));
        Toggle(page).Click();
        Assert.Equal(FeedbackTexts.Numbers.NoAnswers, page.Find(".numbers-none").TextContent);
        Assert.Empty(page.FindAll("dl, .numbers-topics"));
    }

    // Cards alone give a topic its mastery
    [Fact]
    public void OnlyCards_ShowTopics_WithoutAnAccuracy()
    {
        material.Topics(Topics);
        var page = RenderNumbers(Time, Learning with { AnsweredQuestions = 0, AccuracyPercent = null });

        Toggle(page).Click();
        Assert.Equal(["0"], Values(page));
        Assert.Equal(["Zelle", "Lichtreaktion"], Names(page, "strongest"));
    }

    [Fact]
    public void LearningEngineDown_KeepsTheStudyTime_AndTriesAgain()
    {
        statistics.Answer(Time, null).Answer(Time, Learning);
        var page = Render<HomeNumbers>();

        Assert.Equal(FeedbackTexts.Numbers.AnswersFailed, Status(page));
        Assert.Equal(TimeLine, Shown(page));
        Assert.Empty(page.FindAll(".numbers-toggle"));
        Assert.False(IsFolded(page));

        page.Find(".state-actions button").Click();

        AssertComplete(page);
    }

    [Fact]
    public void PlanningDown_KeepsTheRest_AndTriesAgain()
    {
        material.Topics(Topics);
        statistics.Answer(null, Learning).Answer(Time, Learning);
        var page = Render<HomeNumbers>();

        Assert.Equal(FeedbackTexts.Numbers.TimeFailed, Status(page));
        Assert.Empty(page.FindAll(".numbers-time"));
        Toggle(page).Click();
        Assert.Equal(["10", "70 %"], Values(page));
        Assert.Equal(["Zelle", "Lichtreaktion"], Names(page, "strongest"));

        page.Find(".state-actions button").Click();

        AssertComplete(page);
    }

    [Fact]
    public void BothDown_SaysItOnce_AndTriesAgain()
    {
        statistics.Answer(null, null).Answer(Time, Learning);
        var page = Render<HomeNumbers>();

        Assert.Equal(FeedbackTexts.Numbers.LoadFailed, Status(page));
        Assert.Empty(page.FindAll("dl, .numbers-toggle, .numbers-time, .numbers-empty"));

        page.Find(".state-actions button").Click();

        AssertComplete(page);
    }

    [Fact]
    public void FailedCall_NamesTheTrace_AndTriesAgain()
    {
        statistics.Answer(CallOutcome<HomeStatistics>.Failed(TraceId)).Answer(Time, Learning);
        var page = Render<HomeNumbers>();

        Assert.StartsWith(FeedbackTexts.Numbers.LoadFailed, Status(page), StringComparison.Ordinal);
        Assert.Contains(TraceId, page.Find(".numbers-status details").TextContent);

        page.Find(".state-actions button").Click();

        AssertComplete(page);
    }

    // A second failure must not take away what the first call brought
    [Fact]
    public void RetryThatFails_KeepsTheOtherPart()
    {
        statistics.Answer(Time, null).Answer(null, Learning);
        var page = Render<HomeNumbers>();

        page.Find(".state-actions button").Click();

        AssertComplete(page);
    }

    [Fact]
    public void Limit_AsksToWait()
    {
        statistics.Answer(new CallOutcome<HomeStatistics>(CallResult.Limited, Messages: ["Warte einen Moment."]));
        var page = Render<HomeNumbers>();

        Assert.Equal(FeedbackTexts.DueCards.Limited, Status(page));
        Assert.Single(page.FindAll(".state-actions button"));
    }

    [Fact]
    public void SignedOut_LeavesItToTheShell()
    {
        statistics.Answer(CallOutcome<HomeStatistics>.SignedOut);

        Assert.Equal("", Render<HomeNumbers>().Markup.Trim());
    }

    [Fact]
    public void Return_BringsNewNumbers()
    {
        statistics.Answer(Time, Learning).Answer(new StudyTime(1800, 8100), Learning with { AnsweredQuestions = 12 });
        var page = Render<HomeNumbers>();

        signal.Return();

        page.WaitForAssertion(() => Assert.Equal("Lernzeit: heute 30 Min., Woche 2 Std. 15 Min.", Shown(page)), Wait);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Return_ThatFails_KeepsTheNumbers(bool wholeCall)
    {
        statistics.Answer(Time, Learning)
            .Answer(wholeCall ? CallOutcome<HomeStatistics>.Failed(TraceId) : CallOutcome<HomeStatistics>.Ok(new HomeStatistics(null, null)));
        var page = Render<HomeNumbers>();

        signal.Return();

        page.WaitForAssertion(() => Assert.Equal(2, statistics.Calls), Wait);
        AssertComplete(page);
    }

    [Fact]
    public void TopicWithoutAName_IsLeftOut()
    {
        material.Topics(Topics[1..]);
        var page = RenderNumbers(Time, Learning);

        Toggle(page).Click();

        Assert.Equal([FeedbackTexts.Numbers.Weakest], page.FindAll("h3").Select(title => title.TextContent));
        Assert.Equal(["Zellatmung", "Genetik"], Names(page, "weakest"));
        Assert.Equal("", page.Find(".numbers-topics [role=status]").TextContent.Trim());
    }

    [Fact]
    public void NamesMissing_SaysSo_KeepsTheNumbers_AndTriesAgain()
    {
        material.Topics(CallOutcome<IReadOnlyList<TopicInfo>>.Failed(TraceId)).Topics(Topics);
        var page = RenderNumbers(Time, Learning);

        Toggle(page).Click();

        Assert.Equal(FeedbackTexts.Numbers.TopicsFailed, page.Find(".numbers-topics [role=status]").TextContent.Trim());
        Assert.Equal(["10", "70 %"], Values(page));

        page.Find(".numbers-topics .state-actions button").Click();

        Assert.Equal(["Zelle", "Lichtreaktion"], Names(page, "strongest"));
        Assert.Empty(page.FindAll(".state-actions"));
        Assert.Equal((1, 2), (statistics.Calls, material.TopicCalls));
    }

    [Fact]
    public void TopicName_ShowsAsText()
    {
        const string Markup = "<img src=x onerror=alert(1)>";
        material.Topics(new TopicInfo(Cell, Markup, []));
        var page = RenderNumbers(Time, Learning);

        Toggle(page).Click();

        Assert.Equal([Markup], Names(page, "strongest"));
        Assert.Empty(page.FindAll("img"));
    }

    [Fact]
    public void SameTopicInBothLists_ShowsInBoth()
    {
        material.Topics(Topics);
        var only = Topic(Cell, 60, TopicState.Building);
        var page = RenderNumbers(Time, new LearningNumbers(3, 67, [only], [only]));

        Toggle(page).Click();

        Assert.Equal(["Zelle"], Names(page, "strongest"));
        Assert.Equal(["Zelle"], Names(page, "weakest"));
        Assert.Equal(2, page.FindAll(".topic-standing-text").Select(text => text.Id).Distinct().Count());
    }

    // With few topics LearningEngine names a weakness among the strongest too
    [Fact]
    public void Weakness_NeverStandsAmongTheStrongest()
    {
        material.Topics(Topics);
        var weak = Topic(Breath, 30, TopicState.Weakness);
        var page = RenderNumbers(Time, new LearningNumbers(3, 33, [weak], [weak]));

        Toggle(page).Click();

        Assert.Equal([FeedbackTexts.Numbers.Weakest], page.FindAll("h3").Select(title => title.TextContent));
        Assert.Equal(["Zellatmung"], Names(page, "weakest"));
    }

    [Fact]
    public void TopicsOfTheWeaknessList_AreLeftOut_AndAnEmptyListGoes()
    {
        material.Topics(Topics);
        var page = RenderNumbers(Time, Learning);
        Toggle(page).Click();

        page.Render(parameters => parameters.Add(numbers => numbers.Weaknesses, [Breath]));
        Assert.Equal(["Genetik"], Names(page, "weakest"));

        page.Render(parameters => parameters.Add(numbers => numbers.Weaknesses, [Breath, Genes]));
        Assert.Equal([FeedbackTexts.Numbers.Strongest], page.FindAll("h3").Select(title => title.TextContent));
    }

    [Fact]
    public void WithoutTopicsLeft_TheNumbersStillOpen()
    {
        var weak = Topic(Breath, 30, TopicState.Weakness);
        statistics.Answer(Time, new LearningNumbers(3, 33, [weak], [weak]));
        var page = Render<HomeNumbers>(parameters => parameters.Add(numbers => numbers.Weaknesses, [Breath]));

        Toggle(page).Click();

        Assert.Equal(["3", "33 %"], Values(page));
        Assert.Empty(page.FindAll(".numbers-topics"));
        Assert.Equal(0, material.TopicCalls);
    }

    [Fact]
    public async Task AnswerOnItsWay_BringsNewNumbersOnceItIsIn()
    {
        var answer = Guid.NewGuid();
        sync.Track(Cell, answer);
        statistics.Answer(Time, Learning).Answer(Time, Learning with { AnsweredQuestions = 11 });
        var page = Render<HomeNumbers>();
        Toggle(page).Click();
        Assert.Equal("10", Values(page)[0]);

        progress.Answer(new TopicProgress(Cell, 90, TopicState.Secure, answer));
        await sync.WaitAsync(Xunit.TestContext.Current.CancellationToken);
        page.Render(parameters => parameters.Add(numbers => numbers.Weaknesses, []));

        Assert.Equal("11", Values(page)[0]);
        Assert.Equal(2, statistics.Calls);
    }

    [Fact]
    public async Task AnswerInWhileTheNumbersLoad_AsksOnceMore()
    {
        var answer = Guid.NewGuid();
        sync.Track(Cell, answer);
        statistics.Gate = new TaskCompletionSource();
        statistics.Answer(Time, Learning).Answer(Time, Learning with { AnsweredQuestions = 11 });
        var page = Render<HomeNumbers>();
        Assert.Single(page.FindAll(".loading"));
        Assert.True(IsFolded(page));

        progress.Answer(new TopicProgress(Cell, 90, TopicState.Secure, answer));
        await sync.WaitAsync(Xunit.TestContext.Current.CancellationToken);
        statistics.Gate.SetResult();

        page.WaitForAssertion(() => Assert.Equal(2, statistics.Calls), Wait);
        Toggle(page).Click();
        Assert.Equal("11", Values(page)[0]);
    }

    [Fact]
    public void Home_NamesEveryWeaknessOnce()
    {
        material.Topics(Topics);
        progress.Answer(Topic(Breath, 30, TopicState.Weakness), Topic(Light, 40, TopicState.Weakness), Topic(Genes, 55, TopicState.Building));
        statistics.Answer(Time, new LearningNumbers(
            10, 40, [Topic(Genes, 55, TopicState.Building)],
            [Topic(Breath, 30, TopicState.Weakness), Topic(Light, 40, TopicState.Weakness), Topic(Genes, 55, TopicState.Building)]));
        var page = RenderHome();

        page.Find(".numbers-toggle").Click();
        page.Find(".weakness-more").Click();

        Assert.Equal(["Genetik"], Names(page, "weakest"));
        Assert.Equal(["Zellatmung", "Lichtreaktion"], page.FindAll(".weakness-link").Select(link => link.TextContent));
    }

    // Without that list nothing else would name them
    [Fact]
    public void Home_WithoutTheWeaknessList_KeepsThemInTheNumbers()
    {
        material.Topics(Topics);
        progress.Answer(CallOutcome<IReadOnlyList<TopicProgress>>.Failed());
        statistics.Answer(Time, Learning);
        var page = RenderHome();

        page.Find(".numbers-toggle").Click();

        Assert.Equal(["Zellatmung", "Genetik"], Names(page, "weakest"));
    }

    [Fact]
    public void Home_KeepsPlanCardsAndWeaknesses_WithoutTheNumbers()
    {
        material.Topics(Topics);
        progress.Answer(Topic(Breath, 30, TopicState.Weakness));
        statistics.Answer(CallOutcome<HomeStatistics>.Failed(TraceId));
        var page = RenderHome();

        Assert.Single(page.FindAll(".plan-block"));
        Assert.Single(page.FindAll(".due-cards-link"));
        Assert.Single(page.FindAll(".weakness-link"));
        Assert.Single(page.FindAll(".numbers .state-actions button"));
        Assert.Empty(page.FindAll(".numbers-toggle"));
    }

    private IRenderedComponent<HomeNumbers> RenderNumbers(StudyTime? time, LearningNumbers? learning)
    {
        statistics.Answer(time, learning);
        return Render<HomeNumbers>();
    }

    private IRenderedComponent<Home> RenderHome()
    {
        var block = Guid.NewGuid();
        Services.AddSingleton<ITodayPlan>(new FakeTodayPlan().Answer(new TodayPlan(
            new DateOnly(2026, 11, 11), [new PlanBlock(Genes, 15, BlockKind.Learn, Id: block)], null, true, [], [], DailyGoal: DailyGoal.Open, NextBlockId: block)));
        Services.AddSingleton<ILearningGoals>(new FakeLearningGoals());
        Services.AddSingleton<ICards>(new FakeCards());
        Services.AddSingleton<ILearningProgress>(progress);
        AddAuthorization().SetAuthorized("Lernfuchs");
        SetRendererInfo(new RendererInfo("WebAssembly", isInteractive: true));
        return Render<Home>();
    }

    private static TopicProgress Topic(Guid id, int mastery, TopicState state) => new(id, mastery, state, null);

    private static AngleSharp.Dom.IElement Toggle(IRenderedComponent<HomeNumbers> page) => page.Find(".numbers-toggle");

    private static string Status(IRenderedComponent<HomeNumbers> page) => page.Find(".numbers-status[role=status]").TextContent.Trim();

    private static List<string> Values(IRenderedComponent<HomeNumbers> page) =>
        [.. page.FindAll("dd").Select(value => value.TextContent)];

    private static string Shown(IRenderedComponent<HomeNumbers> page) => page.Find(".numbers-time [aria-hidden]").TextContent;

    private static string Spoken(IRenderedComponent<HomeNumbers> page) => page.Find(".numbers-time .visually-hidden").TextContent;

    // Home hides the weaknesses by this class
    private static bool IsFolded(IRenderedComponent<HomeNumbers> page) => page.Find(".numbers").ClassList.Contains("numbers-closed");

    private static List<string> Names<T>(IRenderedComponent<T> page, string list)
        where T : IComponent =>
        [.. page.FindAll($"ul[aria-labelledby=numbers-{list}] .number-topic-link").Select(link => link.TextContent)];

    private static void AssertComplete(IRenderedComponent<HomeNumbers> page)
    {
        if (IsFolded(page))
        {
            Toggle(page).Click();
        }

        Assert.Equal(TimeLine, Shown(page));
        Assert.Equal(["10", "70 %"], Values(page));
        Assert.Equal("", Status(page));
        Assert.Empty(page.FindAll(".numbers > .state-actions"));
    }
}