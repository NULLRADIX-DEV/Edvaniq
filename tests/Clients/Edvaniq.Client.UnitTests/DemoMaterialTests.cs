using Bunit;

using Edvaniq.Client.Core;
using Edvaniq.Client.UI.Feedback;
using Edvaniq.Client.UI.Pages;

using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Client.UnitTests;

// #557: the topics page of the demo says what it is, whatever its goal is called by now
public sealed class DemoMaterialTests : BunitContext
{
    private static readonly LearningGoalInfo Renamed =
        new(Guid.NewGuid(), LearningGoalValues.FreeLearning, "Informatik", null, null, null, "de", null, DateTime.UnixEpoch, InPlan: true);

    public DemoMaterialTests()
    {
        Services.AddQuietProgress();
        Services.AddSingleton<ILearningGoals>(new FakeLearningGoals().List(Renamed));
        Services.AddSingleton(new RetryTiming(
            Interval: TimeSpan.FromMinutes(1), SlowInterval: TimeSpan.FromMinutes(1), SlowAfter: TimeSpan.FromMinutes(1), AnalysisLimit: TimeSpan.FromMinutes(5)));
    }

    [Fact]
    public void Demo_IsMarked_WithItsSource_AndTheWayToDeleteIt()
    {
        var page = RenderPage(Document(DocumentOrigins.Demo, DocumentStatus.Ready));

        var note = page.Find(".material-demo");
        Assert.Contains(FeedbackTexts.Demo.Mark, note.TextContent);
        Assert.Contains(FeedbackTexts.Demo.Source, note.TextContent);
        Assert.Equal(GoalEdit.PathOf(Renamed.Id), note.QuerySelector("a")!.GetAttribute("href"));
        Assert.Equal("Demo-Text", page.Find(".material-item-kind").TextContent);
    }

    [Fact]
    public void OwnMaterial_IsNoDemo()
    {
        var page = RenderPage(Document(null, DocumentStatus.Analyzing));

        Assert.Empty(page.FindAll(".material-demo"));
        Assert.Equal("Eingefügter Text", page.Find(".material-item-kind").TextContent);
        Assert.Contains(FeedbackTexts.Material.AnalyzingHint, page.Find(".material-status").TextContent);
    }

    // The demo needs no AI and no minutes. The folded form is about the user's own material.
    [Theory]
    [InlineData(DocumentStatus.Uploaded)]
    [InlineData(DocumentStatus.Analyzing)]
    [InlineData(DocumentStatus.Ready)]
    public void WhileTheDemoGetsReady_NothingSpeaksOfAiOrMinutes(DocumentStatus status)
    {
        var page = RenderPage(Document(DocumentOrigins.Demo, status));

        var form = page.Find("#material-add");
        Assert.True(form.HasAttribute("hidden"));
        form.Remove();
        var shown = page.Find("main").TextContent;
        Assert.Contains(FeedbackTexts.Demo.Mark, shown);
        Assert.DoesNotContain("KI", shown, StringComparison.Ordinal);
        Assert.DoesNotContain("Minuten", shown, StringComparison.Ordinal);
    }

    private IRenderedComponent<IComponent> RenderPage(DocumentInfo document)
    {
        Services.AddSingleton<ILearningMaterial>(new FakeLearningMaterial().Documents(document));
        JSInterop.Mode = JSRuntimeMode.Loose;
        SetRendererInfo(new RendererInfo("WebAssembly", isInteractive: true));
        return Render(builder =>
        {
            builder.OpenElement(0, "main");
            builder.OpenComponent<Topics>(1);
            builder.CloseComponent();
            builder.CloseElement();
        });
    }

    private static DocumentInfo Document(string? origin, DocumentStatus status) =>
        new(Guid.NewGuid(), "Suchen in Listen", status, DateTimeOffset.UnixEpoch, Origin: origin, LearningGoalId: Renamed.Id);
}