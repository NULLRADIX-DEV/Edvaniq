using Bunit;

using Edvaniq.Client.Core;
using Edvaniq.Client.DesignSystem;
using Edvaniq.Client.UI.Feedback;
using Edvaniq.Client.UI.Pages;
using Edvaniq.Client.UI.Shell;

using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Client.UnitTests;

// #1419: the texts the AI wrote, for a topic and its subtopics
public sealed class LearningTextPageTests : BunitContext
{
    private static readonly Guid Goal = Guid.NewGuid();
    private static readonly Guid Lesson = Guid.NewGuid();
    private static readonly Guid Script = Guid.NewGuid();
    private static readonly SubtopicInfo Core = new(Guid.NewGuid(), "Kern", Lesson);
    private static readonly SubtopicInfo Membrane = new(Guid.NewGuid(), "Membran", Lesson);
    private static readonly TopicInfo Cell = new(Guid.NewGuid(), "Zelle", [Core, Membrane], Lesson, LearningGoalId: Goal);
    private static readonly Guid CoreSection = Guid.NewGuid();
    private static readonly Guid MembraneSection = Guid.NewGuid();

    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

    private readonly FakeTopicDirectory directory = new();
    private readonly FakeSources sources = new();
    private readonly FakeTopicOutlines outlines = new();
    private readonly FakeLearningMaterial material = new();
    private readonly FakeReturnSignal comeback = new();

    public LearningTextPageTests()
    {
        directory.Topics = CallOutcome<IReadOnlyList<TopicInfo>>.Ok([Cell]);
        directory.TopicSections[Core.Id] = [new(Lesson, CoreSection)];
        directory.TopicSections[Membrane.Id] = [new(Lesson, MembraneSection)];
        Stands(DocumentStatus.Ready);
        Services.AddSingleton<ITopicDirectory>(directory);
        Services.AddSingleton<ISources>(sources);
        Services.AddSingleton<ITopicOutlines>(outlines);
        Services.AddSingleton<ILearningMaterial>(material);
        Services.AddSingleton<IReturnSignal>(comeback);
        Services.AddSingleton(new SummaryPolling(TimeSpan.FromMilliseconds(10), TimeSpan.FromSeconds(1)));
        JSInterop.Mode = JSRuntimeMode.Loose;
        SetRendererInfo(new RendererInfo("WebAssembly", isInteractive: true));
    }

    [Fact]
    public void Topic_ShowsTheTextOfEachSubtopic_MarkedAndLabeled()
    {
        Written();

        var page = Open(Cell.Id);

        Assert.Equal("Lerntext zu „Zelle“", page.Find("h1").TextContent);
        Assert.Equal(["Kern", "Membran"], page.FindAll("h2").Select(heading => heading.TextContent));
        Assert.Equal(["Der Kern steuert.", "Die Membran schützt."], Texts(page));
        Assert.All(page.FindAll(".lesson-text"), text => Assert.Equal("true", text.GetAttribute("data-ai-generated")));
        Assert.Equal(2, page.FindAll("[data-ai-generated]").Count);
        Assert.Equal(
            [FeedbackTexts.Sources.AiWithoutMaterial, FeedbackTexts.Sources.AiWithoutMaterial],
            page.FindAll(".lesson-note .ai-label").Select(label => label.TextContent));
        Assert.Equal(FeedbackTexts.LearningText.Ready, page.Find(".lesson-status .visually-hidden").TextContent);
        Assert.Equal($"themen/{Cell.Id}/ueben", page.Find(".lesson-practice a").GetAttribute("href"));
        Assert.Equal(0, outlines.Looks);
    }

    // The names of the subtopics are h2
    [Fact]
    public void HeadingsOfAText_StandBelowTheNameOfItsSubtopic()
    {
        sources.Answer(Source(CoreSection, "Kern", "## Aufbau\n\nMehr."));
        sources.Answer(Source(MembraneSection, "Membran", "# Schutz\n\nMehr."));

        var page = Open(Cell.Id);

        Assert.Equal(["H1", "H2", "H3", "H2", "H3"], page.FindAll("h1, h2, h3, h4").Select(heading => heading.TagName));
    }

    [Fact]
    public void Subtopic_ShowsOnlyItsOwnText()
    {
        Written();

        var page = Open(Membrane.Id);

        Assert.Equal("Lerntext zu „Membran“", page.Find("h1").TextContent);
        Assert.Empty(page.FindAll("h2"));
        Assert.Equal(["Die Membran schützt."], Texts(page));
        Assert.Equal([MembraneSection], sources.Asked);
    }

    [Fact]
    public void RenamedSubtopic_HasItsNewName_AndAHiddenOneStaysAway()
    {
        directory.Topics = CallOutcome<IReadOnlyList<TopicInfo>>.Ok(
            [Cell with { Subtopics = [Core with { Name = "Zellkern" }, Membrane with { Hidden = true }] }]);
        Written();

        var page = Open(Cell.Id);

        Assert.Equal(["Zellkern"], page.FindAll("h2").Select(heading => heading.TextContent));
        Assert.Equal(["Der Kern steuert."], Texts(page));
    }

    [Fact]
    public void OwnMaterialOfTheTopic_IsNotShown()
    {
        var page = Guid.NewGuid();
        directory.TopicSections[Core.Id] = [new(Script, page), new(Lesson, CoreSection)];
        Written();

        Assert.Equal(["Der Kern steuert.", "Die Membran schützt."], Texts(Open(Cell.Id)));
        Assert.DoesNotContain(page, sources.Asked);
    }

    [Fact]
    public void Markup_StaysText()
    {
        sources.Answer(Source(CoreSection, "Kern", "Ein <img src=x onerror=alert(1)> im Text.\n\n## Aufbau\n\nMehr."));

        var page = Open(Core.Id);

        Assert.Empty(page.FindAll("img"));
        Assert.Contains("<img src=x onerror=alert(1)>", page.Find(".lesson-text").TextContent);
        Assert.Equal("Aufbau", page.Find(".lesson-text h2").TextContent);
    }

    [Theory]
    [InlineData(LessonStatus.WaitingForQuota)]
    [InlineData(LessonStatus.WaitingForAi)]
    public void Waiting_SaysWhatFor_AndLooksAgainOnReturn(LessonStatus status)
    {
        Stands(DocumentStatus.Uploaded);
        Missing();
        outlines.Latest.Enqueue(Outline(status));

        var page = Open(Cell.Id);

        var notice = Assert.Single(page.FindAll(".lesson-waits"));
        Assert.Contains(FeedbackTexts.LearningText.NotReady, notice.TextContent);
        Assert.Contains(FeedbackTexts.Outline.Lessons[status], notice.TextContent);
        Assert.Contains(FeedbackTexts.Outline.GoesOn, notice.TextContent);
        Assert.Equal(FeedbackTexts.Outline.CheckAgain, page.Find(".state-actions button").TextContent);
        Assert.Empty(page.FindAll(".lesson-text"));

        sources.Clear();
        Written();
        Stands(DocumentStatus.Ready);
        comeback.Return();
        page.WaitForAssertion(() => Assert.Equal(["Der Kern steuert.", "Die Membran schützt."], Texts(page)), Wait);
        Assert.Empty(page.FindAll(".lesson-waits"));
    }

    [Fact]
    public void WrittenMeanwhile_AppearsByItself()
    {
        Stands(DocumentStatus.Uploaded);
        Missing();
        outlines.Latest.Enqueue(Outline(LessonStatus.Writing));
        var page = Open(Cell.Id);
        Assert.Contains(FeedbackTexts.Outline.Lessons[LessonStatus.Writing], page.Find(".lesson-waits").TextContent);
        Assert.Empty(page.FindAll(".state-actions"));

        // the questions are still to come, the text can be read
        Written();
        Stands(DocumentStatus.Analyzing);

        page.WaitForAssertion(() => Assert.Equal(["Der Kern steuert.", "Die Membran schützt."], Texts(page)), Wait);
    }

    [Fact]
    public async Task Failed_SaysWhy_AndWritesAgain()
    {
        Stands(DocumentStatus.Failed, "Der Text passte nicht.");
        Missing();
        material.Retry(new CallOutcome<DocumentInfo>(CallResult.Limited, Messages: ["Zu viele Aufrufe."]));
        material.Retry(CallOutcome<DocumentInfo>.Ok(Document(DocumentStatus.Uploaded)));

        var page = Open(Cell.Id);

        Assert.Contains(FeedbackTexts.LearningText.Failed, page.Find(".lesson-failed").TextContent);
        Assert.Contains("Der Text passte nicht.", page.Find(".lesson-failed").TextContent);

        await page.Find(".state-actions button").ClickAsync(new());
        Assert.Contains("Zu viele Aufrufe.", page.Find(".lesson-limited").TextContent);

        Stands(DocumentStatus.Uploaded);
        await page.Find(".state-actions button").ClickAsync(new());

        Assert.Equal([Lesson, Lesson], material.Retried);
        Assert.Empty(page.FindAll(".lesson-limited, .lesson-failed"));
        Assert.Contains(FeedbackTexts.LearningText.NotReady, page.Find(".lesson-waits").TextContent);
    }

    [Fact]
    public void WithoutAText_TheWayLeadsBack()
    {
        directory.TopicSections.Clear();

        var page = Open(Cell.Id);

        Assert.Contains(FeedbackTexts.LearningText.None, page.Find(".lesson-none").TextContent);
        Assert.Contains(FeedbackTexts.LearningText.NoneHint, page.Find(".lesson-none").TextContent);
        Assert.Equal("themen", page.Find(".state-actions a").GetAttribute("href"));
    }

    // The topic outlives its deleted text
    [Fact]
    public void DeletedText_CountsAsNone()
    {
        Missing();
        directory.Documents = CallOutcome<IReadOnlyList<DocumentInfo>>.Ok([]);

        Assert.NotNull(Open(Cell.Id).Find(".lesson-none"));
        Assert.Empty(sources.Asked);
    }

    // Nothing comes any more, neither for the page nor for one part of it
    [Fact]
    public async Task FinishedWithoutItsText_CountsAsNone_AndIsNotAskedForAgain()
    {
        Missing();

        var page = Open(Cell.Id);

        Assert.Contains(FeedbackTexts.LearningText.None, page.Find(".lesson-none").TextContent);
        Assert.Empty(page.FindAll(".lesson-waits, .state-actions button"));
        var asked = sources.Asked.Count;
        await Task.Delay(100, Xunit.TestContext.Current.CancellationToken);
        comeback.Return();
        Assert.Equal((asked, 0), (sources.Asked.Count, outlines.Looks));
    }

    [Fact]
    public void OneTextGone_LeavesTheOthers()
    {
        sources.Answer(CoreSection, new CallOutcome<SectionSource>(CallResult.NotFound));
        sources.Answer(Source(MembraneSection, "Membran", "Die Membran schützt."));

        var page = Open(Cell.Id);

        Assert.Equal(["Membran"], page.FindAll("h2").Select(heading => heading.TextContent));
        Assert.Equal(["Die Membran schützt."], Texts(page));
        Assert.Empty(page.FindAll(".lesson-waits, .lesson-none"));
    }

    [Fact]
    public void UnknownTopic_IsGone()
    {
        var page = Open(Guid.NewGuid());

        Assert.Equal(FeedbackTexts.LearningText.Heading, page.Find("h1").TextContent);
        Assert.Contains(FeedbackTexts.Summary.TopicGone, page.Find(".lesson-topic-gone").TextContent);
        Assert.Equal("themen", page.Find(".state-actions a").GetAttribute("href"));
    }

    [Fact]
    public async Task NothingLoads_AndTheSecondTryWorks()
    {
        directory.Topics = CallOutcome<IReadOnlyList<TopicInfo>>.Failed("trace-1");
        Written();
        var page = Open(Cell.Id);
        Assert.Contains(FeedbackTexts.LearningText.LoadFailed, page.Find(".lesson-status").TextContent);
        Assert.Contains("trace-1", page.Find(".lesson-status").TextContent);

        directory.Topics = CallOutcome<IReadOnlyList<TopicInfo>>.Ok([Cell]);
        await page.Find(".state-actions button").ClickAsync(new());

        Assert.Equal(2, page.FindAll(".lesson-text").Count);
        Assert.Empty(page.FindAll(".connection-problem"));
    }

    [Fact]
    public async Task OneFailure_LeavesTheOtherTexts()
    {
        sources.Answer(CoreSection, CallOutcome<SectionSource>.Failed("trace-2"));
        sources.Answer(Source(CoreSection, "Kern", "Der Kern steuert."));
        sources.Answer(Source(MembraneSection, "Membran", "Die Membran schützt."));

        var page = Open(Cell.Id);

        Assert.Equal(["Die Membran schützt."], Texts(page));
        Assert.Equal(["Kern", "Membran"], page.FindAll("h2").Select(heading => heading.TextContent));
        var failed = page.FindAll(".lesson-part")[0];
        Assert.Contains(FeedbackTexts.LearningText.LoadFailed, failed.TextContent);

        await failed.QuerySelector("button")!.ClickAsync(new());

        Assert.Equal(["Der Kern steuert.", "Die Membran schützt."], Texts(page));
        Assert.Empty(page.FindAll(".connection-problem"));
        Assert.Single(sources.Asked, MembraneSection);
    }

    // A screen reader reads the same words again only from a new element
    [Fact]
    public async Task TheSameAnswerTwice_IsANewElement()
    {
        sources.Answer(CoreSection, CallOutcome<SectionSource>.Failed());
        sources.Answer(MembraneSection, new CallOutcome<SectionSource>(CallResult.NotFound));
        Stands(DocumentStatus.Uploaded);
        outlines.Latest.Enqueue(Outline(LessonStatus.WaitingForQuota));
        var page = Open(Cell.Id);
        var failed = page.FindComponent<ConnectionProblem>().Instance;
        var waits = Waiting(page);

        await page.Find(".lesson-part button").ClickAsync(new());
        Assert.NotSame(failed, page.FindComponent<ConnectionProblem>().Instance);
        Assert.Same(waits, Waiting(page));

        await page.FindAll(".state-actions button").Single(button => button.TextContent == FeedbackTexts.Outline.CheckAgain).ClickAsync(new());
        Assert.NotSame(waits, Waiting(page));

        static Notice Waiting(IRenderedComponent<LearningTextPage> page) =>
            page.FindComponents<Notice>().Single(notice => notice.Instance.Title == FeedbackTexts.LearningText.NotReady).Instance;
    }

    [Fact]
    public void AtMostThreeCalls_RunAtOnce()
    {
        SubtopicInfo[] many = [.. Enumerable.Range(1, 6).Select(number => new SubtopicInfo(Guid.NewGuid(), $"Teil {number}", Lesson))];
        directory.Topics = CallOutcome<IReadOnlyList<TopicInfo>>.Ok([Cell with { Subtopics = many }]);
        foreach (var part in many)
        {
            var section = Guid.NewGuid();
            directory.TopicSections[part.Id] = [new(Lesson, section)];
            sources.Answer(Source(section, part.Name, $"Text zu {part.Name}."));
        }

        directory.TopicSectionDelay = TimeSpan.FromMilliseconds(20);

        var page = Open(Cell.Id);

        page.WaitForAssertion(() => Assert.Equal(many.Select(part => $"Text zu {part.Name}."), Texts(page)), Wait);
        Assert.Equal(3, directory.TopicSectionPeak);
    }

    private static string[] Texts(IRenderedComponent<LearningTextPage> page) =>
        [.. page.FindAll(".lesson-text").Select(text => text.TextContent.Trim())];

    private static DocumentInfo Document(DocumentStatus status, string? why = null) =>
        new(Lesson, "Zelle", status, DateTimeOffset.UnixEpoch, why, Origin: DocumentOrigins.Synthetic, LearningGoalId: Goal);

    // The user's own script is always there too
    private void Stands(DocumentStatus status, string? why = null) =>
        directory.Documents = CallOutcome<IReadOnlyList<DocumentInfo>>.Ok(
            [Document(status, why), new(Script, "Skript", DocumentStatus.Ready, DateTimeOffset.UnixEpoch, Origin: DocumentOrigins.Material, LearningGoalId: Goal)]);

    private void Written()
    {
        sources.Answer(Source(CoreSection, "Kern", "Der Kern steuert."));
        sources.Answer(Source(MembraneSection, "Membran", "Die Membran schützt."));
    }

    private void Missing()
    {
        sources.Answer(CoreSection, new CallOutcome<SectionSource>(CallResult.NotFound));
        sources.Answer(MembraneSection, new CallOutcome<SectionSource>(CallResult.NotFound));
    }

    // As Content answers: the window around the section holds a piece of its neighbours
    private static SectionSource Source(Guid section, string name, string text)
    {
        var own = $"# {name}\n\n{text}";
        return new(Lesson, section, "Zelle", SourceFormats.Text, false, Text: $"davor.\n\n{own}\n\n# Danach", Start: 8, Length: own.Length, Position: 1);
    }

    private static CallOutcome<TopicOutline> Outline(LessonStatus status) => CallOutcome<TopicOutline>.Ok(new(
        Guid.NewGuid(), Goal, "Biologie", null, 6, OutlineStatus.Ready, [new("Zelle", ["Kern", "Membran"], new(status, Lesson))], Confirmed: true));

    private IRenderedComponent<LearningTextPage> Open(Guid topic) =>
        Render<LearningTextPage>(parameters => parameters.Add(page => page.TopicId, topic));
}