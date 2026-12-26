using Bunit;

using Edvaniq.Client.Core;
using Edvaniq.Client.UI.Feedback;
using Edvaniq.Client.UI.Pages;

using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Client.UnitTests;

// #555: while the analysis runs the page says how far it is and why it waits
public sealed class MaterialProgressTests : BunitContext
{
    // Polling runs on real time, a busy runner needs a while.
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

    private static readonly DateTimeOffset Created = new(2026, 12, 26, 9, 0, 0, TimeSpan.Zero);

    private static readonly DocumentInfo Script = Document("Skript", 0);
    private static readonly DocumentInfo Essay = Document("Aufsatz", 1);
    private static readonly DocumentInfo Notes = Document("Mitschrift", 2);

    public MaterialProgressTests()
    {
        Services.AddQuietProgress();
        Services.AddSingleton<ILearningGoals>(new FakeLearningGoals());
    }

    [Theory]
    [InlineData(DocumentSteps.Topics, "Themen werden erkannt", FeedbackTexts.Material.AnalyzingHint)]
    [InlineData(DocumentSteps.Questions, "Fragen werden erstellt", FeedbackTexts.Material.QuestionsHint)]
    [InlineData(null, "Wird analysiert", FeedbackTexts.Material.AnalyzingHint)]
    [InlineData("later", "Wird analysiert", FeedbackTexts.Material.AnalyzingHint)]
    public void EachStep_IsNamed_AlsoAnUnknownOne(string? step, string status, string hint)
    {
        var page = RenderPage(new FakeLearningMaterial().Documents(Script with { Step = step }));

        Assert.Contains(status, StatusOf(page, 0));
        Assert.Contains("„Skript“ wird analysiert", Newest(page));
        Assert.Contains(hint, Newest(page));
        Assert.Empty(Progress(page));
    }

    [Theory]
    [InlineData(DocumentStatus.Uploaded)]
    [InlineData(DocumentStatus.Analyzing)]
    public void AiDown_SaysSo_AndThatItGoesOnByItself(DocumentStatus status)
    {
        var page = RenderPage(new FakeLearningMaterial().Documents(Script with { Status = status, WaitsForAi = true }));

        Assert.Contains("Wartet auf die KI", StatusOf(page, 0));
        Assert.Contains(FeedbackTexts.Material.AiDown, Newest(page));
        Assert.Contains(FeedbackTexts.Material.AiDownHint, Newest(page));
        Assert.DoesNotContain("wird analysiert", Newest(page));
    }

    [Fact]
    public void AiBack_TheHintGoes()
    {
        var page = RenderPage(
            new FakeLearningMaterial()
                .Documents(Script with { Step = DocumentSteps.Questions, WaitsForAi = true })
                .Documents(Script with { Step = DocumentSteps.Questions }),
            Quick);

        page.WaitForAssertion(() => Assert.Contains(FeedbackTexts.Material.QuestionsHint, Newest(page)), Wait);
        Assert.DoesNotContain(FeedbackTexts.Material.AiDown, page.Markup);
    }

    // The reasons of Content have their own words, the pause must not cover them
    [Theory]
    [InlineData("KI derzeit nicht verfügbar. Versuch es später noch einmal.")]
    [InlineData("Dein Tageskontingent ist aufgebraucht.")]
    public void FailedForGood_ShowsTheReason_AndTheRetry(string reason)
    {
        var page = RenderPage(new FakeLearningMaterial().Documents(Script with { Status = DocumentStatus.Failed, FailureReason = reason }));

        Assert.Contains(reason, Newest(page));
        Assert.DoesNotContain(FeedbackTexts.Material.AiDown, page.Markup);
        Assert.Contains("Erneut analysieren", page.FindAll("button").Select(button => button.TextContent.Trim()));
    }

    [Fact]
    public void SeveralAtOnce_AreCounted_AndTheListIsOpen()
    {
        var page = RenderPage(new FakeLearningMaterial().Documents(Script, Essay, Done(Notes)));

        Assert.False(page.Find("#material-list").HasAttribute("hidden"));
        Assert.Equal("0 von 2 fertig", Progress(page));

        page.Find("#material-list-heading").Click();

        Assert.True(page.Find("#material-list").HasAttribute("hidden"));
        Assert.Equal("0 von 2 fertig", Progress(page));
    }

    [Fact]
    public void OlderOne_WaitingForTheAi_IsExplainedInTheList()
    {
        var page = RenderPage(new FakeLearningMaterial().Documents(Script, Essay with { WaitsForAi = true }));

        Assert.Contains("Wartet auf die KI", StatusOf(page, 1));
        Assert.Equal(FeedbackTexts.Material.AiDownHint, page.FindAll(".material-list > li")[1].QuerySelector(".material-item-reason")!.TextContent);
        Assert.DoesNotContain(FeedbackTexts.Material.AiDown, Newest(page));
    }

    // A failed one is not done, and stays in the line when the list is folded up
    [Fact]
    public async Task FailedOne_StaysVisible_WithTheListFoldedUp()
    {
        var page = RenderPage(
            new FakeLearningMaterial()
                .Documents(Script, Essay, Notes)
                .Documents(Done(Script), Failed(Essay), Done(Notes)),
            Quick);
        page.WaitForAssertion(() => Assert.Equal("2 von 3 fertig, 1 fehlgeschlagen", Progress(page)), Wait);

        // The end of the polling may still render, so the click waits for its handler
        await page.InvokeAsync(() => page.Find("#material-list-heading").ClickAsync(new MouseEventArgs()));

        Assert.True(page.Find("#material-list").HasAttribute("hidden"));
        Assert.Equal("2 von 3 fertig, 1 fehlgeschlagen", Progress(page));
    }

    [Fact]
    public void AllDone_TheCountGoes()
    {
        var page = RenderPage(
            new FakeLearningMaterial().Documents(Script, Essay).Documents(Done(Script), Essay).Documents(Done(Script), Done(Essay)), Quick);

        page.WaitForAssertion(() => Assert.Contains("sind da", Newest(page)), Wait);
        page.WaitForAssertion(() => Assert.Empty(Progress(page)), Wait);
    }

    // A screen reader hears every change of a region, the same answer must not make one
    [Fact]
    public void Polling_ChangesTheRegions_OnlyWithTheStepOrTheCount()
    {
        var topics = Script with { Step = DocumentSteps.Topics };
        var questions = Script with { Step = DocumentSteps.Questions };
        var material = new FakeLearningMaterial()
            .Documents(topics, Essay).Documents(topics, Essay).Documents(topics, Essay)
            .Documents(questions, Essay).Documents(questions, Essay)
            .Documents(questions, Done(Essay)).Documents(questions, Done(Essay)).Documents(questions, Done(Essay));
        var heard = new List<(string Newest, string Progress)>();
        var page = RenderPage(material, Quick);
        page.OnMarkupUpdated += (_, _) =>
        {
            lock (heard)
            {
                heard.Add((Newest(page), Progress(page)));
            }
        };

        page.WaitForAssertion(() => Assert.True(material.DocumentCalls > 12), Wait);

        lock (heard)
        {
            var changes = heard.Where((now, index) => index == 0 || now != heard[index - 1]).ToList();
            Assert.InRange(changes.Count, 1, 3);
            Assert.Equal("1 von 2 fertig", changes[^1].Progress);
            Assert.Contains(FeedbackTexts.Material.QuestionsHint, changes[^1].Newest);
        }
    }

    // Rating the topics can start while the questions still come
    [Fact]
    public void QuestionsStillComing_TheTopicsAreThere()
    {
        var topic = new TopicInfo(Guid.NewGuid(), "Photosynthese", [], Script.Id);
        var page = RenderPage(
            new FakeLearningMaterial()
                .Documents(Script with { Step = DocumentSteps.Topics }).Documents(Script with { Step = DocumentSteps.Questions })
                .Topics().Topics(topic),
            Quick);

        page.WaitForAssertion(() => Assert.Contains("Photosynthese", page.Find(".topic-list").TextContent), Wait);
        Assert.Contains(FeedbackTexts.Material.QuestionsHint, Newest(page));
    }

    [Fact]
    public async Task OlderOneTakingLong_IsNamed_AndWaitingOnFollowsAgain()
    {
        var material = new FakeLearningMaterial().Documents(Done(Script), Essay);
        var page = RenderPage(material, Quick with { AnalysisLimit = TimeSpan.FromMilliseconds(60) });
        page.WaitForAssertion(() => Assert.Contains("Die Analyse von „Aufsatz“ dauert länger als gedacht.", Progress(page)), Wait);
        var calls = material.DocumentCalls;

        await page.InvokeAsync(() =>
            page.FindAll("button").Single(button => button.TextContent.Trim() == FeedbackTexts.Material.KeepWaiting).ClickAsync(new MouseEventArgs()));

        page.WaitForAssertion(() => Assert.True(material.DocumentCalls > calls), Wait);
    }

    [Fact]
    public void BackInTheApp_TheStepIsTheCurrentOne()
    {
        var signal = new FakeReturnSignal();
        Services.AddSingleton<IReturnSignal>(signal);
        var material = new FakeLearningMaterial()
            .Documents(Script with { Step = DocumentSteps.Topics, WaitsForAi = true })
            .Documents(Script with { Step = DocumentSteps.Questions });
        var page = RenderPage(material, Still with { AnalysisLimit = TimeSpan.Zero });
        page.WaitForAssertion(() => Assert.Contains(FeedbackTexts.Material.AnalysisSlowHint, Newest(page)), Wait);

        signal.Return();

        page.WaitForAssertion(() => Assert.Contains("Fragen werden erstellt", StatusOf(page, 0)), Wait);
        Assert.DoesNotContain(FeedbackTexts.Material.AiDown, page.Markup);
    }

    private static readonly RetryTiming Quick = new(
        Interval: TimeSpan.FromMilliseconds(10), SlowInterval: TimeSpan.FromMilliseconds(10), SlowAfter: TimeSpan.FromMilliseconds(20), AnalysisLimit: TimeSpan.FromSeconds(20));

    private static readonly RetryTiming Still = new(
        Interval: TimeSpan.FromMinutes(1), SlowInterval: TimeSpan.FromMinutes(1), SlowAfter: TimeSpan.FromMinutes(1), AnalysisLimit: TimeSpan.FromMinutes(5));

    private IRenderedComponent<Topics> RenderPage(FakeLearningMaterial material, RetryTiming? timing = null)
    {
        Services.AddSingleton<ILearningMaterial>(material);
        Services.AddSingleton(timing ?? Still);
        JSInterop.Mode = JSRuntimeMode.Loose;
        SetRendererInfo(new RendererInfo("WebAssembly", isInteractive: true));
        return Render<Topics>();
    }

    private static string Newest(IRenderedComponent<Topics> page) => page.Find(".material-status").TextContent;

    private static string Progress(IRenderedComponent<Topics> page) => page.Find(".material-progress").TextContent.Trim();

    private static string StatusOf(IRenderedComponent<Topics> page, int item) =>
        page.FindAll(".material-list > li")[item].QuerySelector(".material-item-status")!.TextContent;

    private static DocumentInfo Done(DocumentInfo document) => document with { Status = DocumentStatus.Ready };

    private static DocumentInfo Failed(DocumentInfo document) => document with { Status = DocumentStatus.Failed, FailureReason = "Grund." };

    private static DocumentInfo Document(string title, int minutesAgo) =>
        new(Guid.NewGuid(), title, DocumentStatus.Analyzing, Created.AddMinutes(-minutesAgo));
}