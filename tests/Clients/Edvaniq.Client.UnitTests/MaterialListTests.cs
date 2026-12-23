using AngleSharp.Dom;

using Bunit;

using Edvaniq.Client.Core;
using Edvaniq.Client.UI.Feedback;
using Edvaniq.Client.UI.Pages;

using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Client.UnitTests;

// #285: the topics page lists every document with kind and status, a failed one restarts alone
public sealed class MaterialListTests : BunitContext
{
    private const string TraceId = "4bf92f3577b34da6a3ce929d0e0e4736";

    // Polling runs on real time, a busy runner needs a while.
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

    private static readonly Guid Newest = Guid.Parse("0b6f7a1e-6a5d-4a8e-9a11-2b9f1c3d4e01");
    private static readonly Guid Middle = Guid.Parse("3a4b5c6d-7e8f-4a9b-8c0d-1e2f3a4b5c03");
    private static readonly Guid Oldest = Guid.Parse("7c1d2e3f-4a5b-4c6d-8e7f-9a0b1c2d3e02");
    private static readonly DateTimeOffset Created = new(2026, 11, 11, 9, 0, 0, TimeSpan.Zero);

    private static readonly DocumentInfo Script =
        new(Newest, "Skript", DocumentStatus.Ready, Created, Source: DocumentSource.File, Format: DocumentFormats.Pdf);

    private static readonly DocumentInfo Essay =
        new(Middle, "Aufsatz", DocumentStatus.Analyzing, Created.AddMinutes(-1), Source: DocumentSource.File, Format: DocumentFormats.Docx);

    private static readonly DocumentInfo Notes =
        new(Oldest, "Mitschrift", DocumentStatus.Failed, Created.AddMinutes(-2), FailureReason: "Die KI war gerade nicht erreichbar.");

    public MaterialListTests()
    {
        Services.AddSingleton<ILearningGoals>(new FakeLearningGoals());
        Services.AddSingleton(new RetryTiming(
            Interval: TimeSpan.FromMilliseconds(10),
            SlowInterval: TimeSpan.FromMilliseconds(10),
            SlowAfter: TimeSpan.FromMilliseconds(20),
            AnalysisLimit: TimeSpan.FromSeconds(5)));
    }

    // AC1: name, kind, status and reason, newest first. Only a failed one gets a retry.
    [Fact]
    public void EachDocument_ShowsNameKindAndStatus()
    {
        var page = RenderPage(new FakeLearningMaterial().Documents(Script, Essay, Notes));

        Assert.Equal(FeedbackTexts.MaterialList.Heading, page.Find("#material-list-heading").TextContent);
        var items = Items(page);
        Assert.Equal(["Skript", "Aufsatz", "Mitschrift"], items.Select(item => item.QuerySelector(".material-item-title")!.TextContent));
        Assert.Equal(["PDF", "Word-Dokument", "Eingefügter Text"], items.Select(item => item.QuerySelector(".material-item-kind")!.TextContent));
        Assert.Equal(["Bereit", "Wird analysiert", "Fehlgeschlagen"], items.Select(StatusText));
        Assert.Equal("Die KI war gerade nicht erreichbar.", items[2].QuerySelector(".material-item-reason")!.TextContent);
        Assert.Null(items[0].QuerySelector("button.material-retry"));
        Assert.Null(items[1].QuerySelector("button.material-retry"));
        var retry = items[2].QuerySelector("button.material-retry")!;
        Assert.Equal("Erneut analysieren", retry.TextContent.Trim());
        Assert.Equal("Erneut analysieren: Mitschrift", retry.GetAttribute("aria-label"));
    }

    [Theory]
    [InlineData(DocumentFormats.Text, "Textdatei")]
    [InlineData(DocumentFormats.Markdown, "Markdown-Datei")]
    [InlineData(null, "Datei")]
    [InlineData("Odt", "Datei")]
    public void KindOfFile_IsNamed(string? format, string kind)
    {
        var page = RenderPage(new FakeLearningMaterial().Documents(Script with { Format = format }));

        Assert.Equal(kind, Items(page)[0].QuerySelector(".material-item-kind")!.TextContent);
    }

    // AC4: each status has its own shape and its word, color only adds to that.
    [Fact]
    public void Status_IsNotColorAlone()
    {
        var waiting = Essay with { Id = Guid.NewGuid(), Status = DocumentStatus.Uploaded };
        var page = RenderPage(new FakeLearningMaterial().Documents(Script, Essay, waiting, Notes));

        var symbols = Items(page).Select(item => item.QuerySelector(".material-item-status .status-symbol")!.ClassName).ToList();
        Assert.Equal(
            ["status-symbol status-symbol-success", "status-symbol status-symbol-info", "status-symbol status-symbol-info", "status-symbol status-symbol-error"],
            symbols);
        Assert.Equal("Wartet auf die Analyse", StatusText(Items(page)[2]));
    }

    // AC1: an older failed document starts again on its own, the page follows it until it is done.
    [Fact]
    public void OlderFailedDocument_StartsAgain_AndIsFollowed()
    {
        var material = new FakeLearningMaterial()
            .Documents(Script, Notes)
            .Documents(Script, Notes with { Status = DocumentStatus.Ready, FailureReason = null })
            .Retry(CallOutcome<DocumentInfo>.Ok(Notes with { Status = DocumentStatus.Uploaded, FailureReason = null }));
        var page = RenderPage(material);

        Items(page)[1].QuerySelector("button.material-retry")!.Click();

        Assert.Equal([Oldest], material.Retried);
        page.WaitForAssertion(() => Assert.Equal("Bereit", StatusText(Items(page)[1])), Wait);
        Assert.Empty(page.FindAll("button.material-retry"));
    }

    // A limit holds a retry up: it says so at that document, the newest one's region stays as it was.
    [Fact]
    public void RetryHeldUp_SaysWhy_AtItsDocument()
    {
        var material = new FakeLearningMaterial()
            .Documents(Script, Notes)
            .Retry(new CallOutcome<DocumentInfo>(CallResult.Limited, Messages: ["Du hast heute schon zu viel neu gestartet."]));
        var page = RenderPage(material);

        Items(page)[1].QuerySelector("button.material-retry")!.Click();

        var held = Items(page)[1].QuerySelector(".material-item-problem .material-retry-limit")!;
        Assert.Contains("Du hast heute schon zu viel neu gestartet.", held.TextContent);
        Assert.Empty(page.FindAll(".material-status .material-retry-limit"));
        Assert.NotNull(Items(page)[1].QuerySelector("button.material-retry"));
    }

    [Fact]
    public void RetryNotThrough_SaysSo_WithTheTrace()
    {
        var material = new FakeLearningMaterial()
            .Documents(Script, Notes)
            .Retry(CallOutcome<DocumentInfo>.Failed(TraceId));
        var page = RenderPage(material);

        Items(page)[1].QuerySelector("button.material-retry")!.Click();

        var problem = page.WaitForElement(".material-item-problem .connection-problem");
        Assert.Contains(FeedbackTexts.Retry.NotThrough, problem.TextContent);
        Assert.Contains(TraceId, problem.TextContent);
    }

    // AC2: an older document in analysis updates by itself, its topics come along once it is done
    [Fact]
    public void OlderAnalysis_UpdatesByItself()
    {
        var material = new FakeLearningMaterial()
            .Documents(Script, Essay)
            .Documents(Script, Essay)
            .Documents(Script, Essay with { Status = DocumentStatus.Ready });
        var page = RenderPage(material);

        Assert.Equal("Wird analysiert", StatusText(Items(page)[1]));
        page.WaitForAssertion(() => Assert.Equal("Bereit", StatusText(Items(page)[1])), Wait);
        Assert.Equal(2, material.TopicCalls);
    }

    // AC3: without material there is no list, the page says what to do next.
    [Fact]
    public void WithoutMaterial_ThereIsNoList()
    {
        var page = RenderPage(new FakeLearningMaterial());

        Assert.Contains(FeedbackTexts.Material.Empty, page.Find("[role=status]").TextContent);
        Assert.Empty(page.FindAll(".material-list"));
    }

    [Fact]
    public void Titles_AreText()
    {
        var page = RenderPage(new FakeLearningMaterial().Documents(Notes with { Title = "<b>fett</b>" }));

        Assert.Empty(page.FindAll(".material-list b"));
        Assert.Equal("<b>fett</b>", Items(page)[0].QuerySelector(".material-item-title")!.TextContent);
    }

    private IRenderedComponent<Topics> RenderPage(FakeLearningMaterial material)
    {
        Services.AddSingleton<ILearningMaterial>(material);
        JSInterop.Mode = JSRuntimeMode.Loose;
        SetRendererInfo(new RendererInfo("WebAssembly", isInteractive: true));
        return Render<Topics>();
    }

    private static IReadOnlyList<IElement> Items(IRenderedComponent<Topics> page) => page.FindAll(".material-list > li");

    // The visible word, without the one for screen readers in front of it.
    private static string StatusText(IElement item)
    {
        var status = item.QuerySelector(".material-item-status")!;
        return Squeeze(status.TextContent)[(Squeeze(status.QuerySelector(".visually-hidden")!.TextContent).Length + 1)..];
    }

    private static string Squeeze(string text) =>
        string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}