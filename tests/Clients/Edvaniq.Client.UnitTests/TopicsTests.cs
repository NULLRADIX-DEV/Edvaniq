using Bunit;

using Edvaniq.Client.Core;
using Edvaniq.Client.UI.Feedback;
using Edvaniq.Client.UI.Pages;

using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Client.UnitTests;

// The user pastes a text, follows its analysis and sees the topics come in by themselves. The page follows the newest
// text, the topics of all texts stay visible.
public sealed class TopicsTests : BunitContext
{
    private const string TraceId = "4bf92f3577b34da6a3ce929d0e0e4736";

    // Polling runs on real time, a busy runner needs a while.
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

    private static readonly Guid Newest = Guid.Parse("0b6f7a1e-6a5d-4a8e-9a11-2b9f1c3d4e01");
    private static readonly Guid Older = Guid.Parse("7c1d2e3f-4a5b-4c6d-8e7f-9a0b1c2d3e02");
    private static readonly DateTimeOffset Created = new(2026, 11, 11, 9, 0, 0, TimeSpan.Zero);

    private static readonly TopicInfo NewTopic = new(
        Guid.NewGuid(), "Photosynthese", [new SubtopicInfo(Guid.NewGuid(), "Lichtreaktion", Newest)], Newest);

    private static readonly TopicInfo OldTopic = new(Guid.NewGuid(), "Zellatmung", [], Older);

    public TopicsTests()
    {
        Services.AddQuietProgress();
        Services.AddSingleton<ILearningGoals>(new FakeLearningGoals());
        Services.AddSingleton(new RetryTiming(
            Interval: TimeSpan.FromMilliseconds(10),
            SlowInterval: TimeSpan.FromMilliseconds(10),
            SlowAfter: TimeSpan.FromMilliseconds(20),
            AnalysisLimit: TimeSpan.FromMilliseconds(40)));
    }

    // AC4: without a text the page says what to do next and offers the form right there.
    [Fact]
    public void WithoutADocument_ShowsTheNextStep()
    {
        Services.AddSingleton<ILearningGoals>(FakeLearningGoals.WithOne());
        var page = RenderPage(new FakeLearningMaterial());

        Assert.Contains(FeedbackTexts.Material.GoalEmpty, Status(page));
        Assert.Empty(page.FindAll("a[href='lernziele/neu']"));
        Assert.False(page.Find("#material-add").HasAttribute("hidden"));
        Assert.Empty(page.FindAll("#material-add-toggle"));
        Assert.NotNull(page.Find("textarea#paste-text"));
        Assert.Empty(page.FindAll(".topic-list"));
    }

    // #558: without a goal the wizard is the main step, the form stays within reach
    [Fact]
    public void WithoutAGoal_LeadsToTheWizard_AndFoldsTheForm()
    {
        var page = RenderPage(new FakeLearningMaterial());

        Assert.Contains(FeedbackTexts.Plan.NoGoal, Status(page));
        Assert.Contains(FeedbackTexts.GoalStart.NoGoalHint, Status(page));
        var next = page.Find(".state-actions a.button");
        Assert.Equal(("lernziele/neu", FeedbackTexts.Plan.NoGoalLink), (next.GetAttribute("href"), next.TextContent));
        Assert.True(page.Find("#material-add").HasAttribute("hidden"));

        page.Find("#material-add-toggle").Click();

        Assert.False(page.Find("#material-add").HasAttribute("hidden"));
    }

    // AC2 and AC3: while the text is analyzed the page says so, and the topics come without a click.
    [Fact]
    public void Analysis_IsShown_AndTheTopicsAppearByThemselves()
    {
        var material = new FakeLearningMaterial()
            .Documents(Document(DocumentStatus.Analyzing))
            .Documents(Document(DocumentStatus.Analyzing))
            .Documents(Document(DocumentStatus.Ready))
            .Topics()
            .Topics(NewTopic);

        var page = RenderPage(material);

        Assert.Contains("„Skript Bio“ wird analysiert", Status(page));
        page.WaitForAssertion(() => Assert.Contains("Die Themen aus „Skript Bio“ sind da.", Status(page)), Wait);
        Assert.Equal(["Photosynthese", "Lichtreaktion"], page.FindAll(".topic-list li").Select(Name));
        Assert.Equal(2, material.TopicCalls);

        // #294: right after the analysis the directory is one step away.
        Assert.Equal("themen/verzeichnis", page.Find(".material-directory").GetAttribute("href"));
    }

    // #295 AC3: after the analysis the page offers to review the topics, never blocks practising, and can skip it. The hint
    // names where the review is later, as the shell labels it.
    [Fact]
    public void AfterTheAnalysis_TheReviewIsOffered_AndCanBeSkipped()
    {
        var material = new FakeLearningMaterial().Documents(Document(DocumentStatus.Analyzing)).Documents(Document(DocumentStatus.Ready)).Topics(NewTopic);
        var page = RenderPage(material);

        page.WaitForAssertion(() => Assert.Contains(FeedbackTexts.Material.Review, Status(page)), Wait);
        var review = page.Find(".material-review a");
        Assert.Equal(("themen/verzeichnis", FeedbackTexts.Material.ReviewLink), (review.GetAttribute("href"), review.TextContent));
        Assert.NotEmpty(page.FindAll(".topic-list a"));

        page.Find(".material-review button").Click();

        page.WaitForAssertion(() => Assert.Contains(FeedbackTexts.Material.ReviewSkipped, Status(page)), Wait);
        Assert.Contains($"„{page.Find(".material-directory").TextContent}“", FeedbackTexts.Material.ReviewSkipped);
        Assert.Empty(page.FindAll(".material-review"));
        Assert.Equal(["Photosynthese", "Lichtreaktion"], page.FindAll(".topic-list li").Select(Name));
        Assert.NotEmpty(page.FindAll(".topic-list a"));
    }

    // Content is Ready only once Knowledge has the topics. A text on known topics only brings no topic with its id (#208),
    // the page still loads the topics once more and is done.
    [Fact]
    public async Task TextOnKnownTopicsOnly_IsDone_AfterOneMoreLoadOfTheTopics()
    {
        var material = new FakeLearningMaterial()
            .Documents(Document(DocumentStatus.Analyzing), Document(DocumentStatus.Ready, id: Older))
            .Documents(Document(DocumentStatus.Ready), Document(DocumentStatus.Ready, id: Older))
            .Topics(OldTopic);

        var page = RenderPage(material);

        page.WaitForAssertion(() => Assert.Contains("Die Themen aus „Skript Bio“ sind da.", Status(page)), Wait);
        Assert.Equal("Zellatmung", Name(page.Find(".topic-list li")));
        await Task.Delay(100, Xunit.TestContext.Current.CancellationToken);
        Assert.Equal((2, 2), (material.DocumentCalls, material.TopicCalls));
    }

    // The form stays in the page while it is folded up, so nothing typed is lost.
    [Fact]
    public void AddingMaterial_FoldsUp_AndKeepsWhatWasTyped()
    {
        var page = RenderPage(new FakeLearningMaterial().Documents(Document(DocumentStatus.Ready)).Topics(NewTopic));
        AssertOpen(page, false);
        Assert.Empty(page.FindAll(".material-draft"));

        page.Find("#material-add-toggle").Click();
        AssertOpen(page, true);
        page.Find("#paste-text").Change("Mein Text");
        page.Find("#material-kind-file").Change(true);
        page.Find("#material-kind-text").Change(true);
        page.Find("#material-add-toggle").Click();

        AssertOpen(page, false);
        Assert.Equal(FeedbackTexts.Material.DraftKept, page.Find(".material-draft").TextContent);
        Assert.Equal("Mein Text", page.Find("#paste-text").GetAttribute("value"));
    }

    [Fact]
    public void SentText_FoldsTheFormUp_AFailedOneDoesNot()
    {
        var material = new FakeLearningMaterial().Documents(Document(DocumentStatus.Ready, id: Older)).Topics(OldTopic)
            .Paste(CallOutcome<DocumentInfo>.Failed())
            .Paste(CallOutcome<DocumentInfo>.Ok(Document(DocumentStatus.Analyzing)));
        var page = RenderPage(material);
        page.Find("#material-add-toggle").Click();
        page.Find("#paste-text").Change("Mein Text");
        page.Find("#material-confirm").Change(true);

        page.Find(".paste-form").Submit();
        AssertOpen(page, true);

        page.Find(".paste-form").Submit();
        AssertOpen(page, false);
        Assert.Empty(page.FindAll(".material-draft"));
        JSInterop.VerifyFocusAsyncInvoke();
    }

    [Fact]
    public void MaterialList_IsFoldedUp()
    {
        var page = RenderPage(new FakeLearningMaterial().Documents(Document(DocumentStatus.Ready)).Topics(NewTopic));
        Assert.True(page.Find("#material-list").HasAttribute("hidden"));

        page.Find("#material-list-heading").Click();
        Assert.False(page.Find("#material-list").HasAttribute("hidden"));
    }

    // The newest one says so above, of an older one only the list tells.
    [Fact]
    public void MaterialList_StandsOpen_WhenAnOlderOneFailed()
    {
        var page = RenderPage(new FakeLearningMaterial()
            .Documents(Document(DocumentStatus.Ready), Document(DocumentStatus.Failed, id: Older)).Topics(NewTopic));
        Assert.False(page.Find("#material-list").HasAttribute("hidden"));
    }

    private static void AssertOpen(IRenderedComponent<Topics> page, bool open)
    {
        Assert.Equal(!open, page.Find("#material-add").HasAttribute("hidden"));
        Assert.Equal(open ? "true" : "false", page.Find("#material-add-toggle").GetAttribute("aria-expanded"));
    }

    // Every topic and subtopic leads to a question of its own, the link names it for a screen reader.
    [Fact]
    public void EachTopic_LeadsToItsQuestion()
    {
        var material = new FakeLearningMaterial()
            .Documents(Document(DocumentStatus.Ready))
            .Topics(NewTopic);

        var page = RenderPage(material);

        var links = page.FindAll(".topic-list a.practice-link");
        Assert.Equal(
            [$"themen/{NewTopic.Id}/ueben", $"themen/{NewTopic.Subtopics[0].Id}/ueben"],
            links.Select(link => link.GetAttribute("href")));
        Assert.Equal(["Üben zu „Photosynthese“", "Üben zu „Lichtreaktion“"], links.Select(link => link.TextContent));
    }

    // #346: every topic and subtopic leads to its summary too.
    [Fact]
    public void EachTopic_LeadsToItsSummary()
    {
        var material = new FakeLearningMaterial()
            .Documents(Document(DocumentStatus.Ready))
            .Topics(NewTopic);

        var page = RenderPage(material);

        var links = page.FindAll(".topic-list a.summary-link");
        Assert.Equal(
            [$"themen/{NewTopic.Id}/zusammenfassung", $"themen/{NewTopic.Subtopics[0].Id}/zusammenfassung"],
            links.Select(link => link.GetAttribute("href")));
        Assert.Equal(["Zusammenfassung zu „Photosynthese“", "Zusammenfassung zu „Lichtreaktion“"], links.Select(link => link.TextContent));
    }

    // The topics of earlier texts stay, the state follows the newest text.
    [Fact]
    public void EarlierTopics_StayVisible_WhileANewTextIsAnalyzed()
    {
        var material = new FakeLearningMaterial()
            .Documents(Document(DocumentStatus.Analyzing), Document(DocumentStatus.Ready, id: Older))
            .Topics(OldTopic);

        var page = RenderPage(material);

        Assert.Contains("wird analysiert", Status(page));
        Assert.Equal("Zellatmung", Name(page.Find(".topic-list li")));
        Assert.True(page.Find("#material-add").HasAttribute("hidden"));
    }

    // Opened again after the analysis, the page shows the topics at once and asks no more.
    [Fact]
    public void Reopened_WhenAllIsDone_ShowsTheTopics_AndStopsAsking()
    {
        var material = new FakeLearningMaterial()
            .Documents(Document(DocumentStatus.Ready))
            .Topics(NewTopic, OldTopic);

        var page = RenderPage(material);

        Assert.DoesNotContain("sind da", Status(page));
        Assert.Empty(page.FindAll(".material-review"));
        Assert.Equal(["Photosynthese", "Lichtreaktion", "Zellatmung"], page.FindAll(".topic-list li").Select(Name));
        Assert.Equal(1, material.DocumentCalls);
        Assert.Equal(1, material.TopicCalls);
    }

    [Fact]
    public void Paste_SendsTheText_AndFollowsItsAnalysis()
    {
        var material = new FakeLearningMaterial()
            .Documents()
            .Documents(Document(DocumentStatus.Ready))
            .Paste(CallOutcome<DocumentInfo>.Ok(Document(DocumentStatus.Uploaded)))
            .Topics()
            .Topics(NewTopic);
        var page = RenderPage(material);
        page.Confirm();

        page.Find("#paste-title").Input("  Skript Bio  ");
        page.Find("#paste-text").Change("Die Photosynthese …");
        page.Find("form").Submit();

        Assert.Equal([("Skript Bio", "Die Photosynthese …")], material.Pasted);
        page.WaitForAssertion(() => Assert.Contains("sind da", Status(page)), Wait);
        Assert.Equal("", page.Find("#paste-text").GetAttribute("value") ?? "");
    }

    [Fact]
    public void Paste_WithoutATitle_LeavesItToContent()
    {
        var material = new FakeLearningMaterial().Paste(CallOutcome<DocumentInfo>.Ok(Document(DocumentStatus.Uploaded)));
        var page = RenderPage(material);
        page.Confirm();

        page.Find("#paste-text").Change("Text");
        page.Find("form").Submit();

        Assert.Null(Assert.Single(material.Pasted).Title);
    }

    [Theory]
    [InlineData("", "Der Text ist leer.")]
    [InlineData("   ", "Der Text ist leer.")]
    public void EmptyText_IsNotSent(string text, string hint)
    {
        var material = new FakeLearningMaterial();
        var page = RenderPage(material);

        page.Find("#paste-text").Change(text);
        page.Find("form").Submit();

        Assert.Empty(material.Pasted);
        AssertError(page, "paste-text", hint);
    }

    // The limit counts like Content and the browser count: UTF-16 units.
    [Fact]
    public void TextAboveTheLimit_IsNotSent_AndSaysTheLimit()
    {
        var material = new FakeLearningMaterial().Paste(CallOutcome<DocumentInfo>.Ok(Document(DocumentStatus.Uploaded)));
        var page = RenderPage(material);
        page.Confirm();

        page.Find("#paste-text").Change(new string('a', HttpLearningMaterial.TextMaxLength + 1));
        page.Find("form").Submit();

        Assert.Empty(material.Pasted);
        AssertError(page, "paste-text", "höchstens 200.000 Zeichen");

        page.Find("#paste-text").Change(new string('a', HttpLearningMaterial.TextMaxLength));
        page.Find("form").Submit();

        Assert.Single(material.Pasted);
    }

    [Fact]
    public void TitleAboveTheLimit_IsNotSent()
    {
        var material = new FakeLearningMaterial();
        var page = RenderPage(material);

        page.Find("#paste-title").Input(new string('t', 81));
        page.Find("#paste-text").Change("Text");
        page.Find("form").Submit();

        Assert.Empty(material.Pasted);
        AssertError(page, "paste-title", "höchstens 80 Zeichen");
    }

    private static void AssertError(IRenderedComponent<Topics> page, string field, string text)
    {
        Assert.Contains(text, page.Find($"#{field}-error").TextContent);
        Assert.Equal("true", page.Find($"#{field}").GetAttribute("aria-invalid"));
        Assert.Contains($"{field}-error", page.Find($"#{field}").GetAttribute("aria-describedby"));
    }

    // Content's own words, as they are.
    [Fact]
    public void RefusedByContent_ShowsItsMessage()
    {
        var material = new FakeLearningMaterial().Paste(new CallOutcome<DocumentInfo>(CallResult.Rejected, Messages: ["Grund von Content."]));
        var page = RenderPage(material);
        page.Confirm();

        page.Find("#paste-text").Change("Text");
        page.Find("form").Submit();

        Assert.Equal("Grund von Content.", page.Find(".paste-status[role=alert] p").TextContent);
    }

    // A text that did not get through stays in the form, sending it again is the retry.
    [Fact]
    public void PasteNotThrough_KeepsTheText_AndNamesTheTrace()
    {
        var material = new FakeLearningMaterial()
            .Paste(CallOutcome<DocumentInfo>.Failed(TraceId))
            .Paste(CallOutcome<DocumentInfo>.Ok(Document(DocumentStatus.Uploaded)));
        var page = RenderPage(material);
        page.Confirm();

        page.Find("#paste-text").Change("Mein Text");
        page.Find("form").Submit();

        Assert.Contains("Der Text ist nicht angekommen.", page.Find(".paste-status[role=alert]").TextContent);
        Assert.Equal(TraceId, page.Find(".paste-status[role=alert] .request-id code").TextContent);
        Assert.Equal("Mein Text", page.Find("#paste-text").GetAttribute("value"));

        page.Find("form").Submit();

        Assert.Equal(["Mein Text", "Mein Text"], material.Pasted.Select(paste => paste.Text));
        Assert.Empty(page.FindAll(".paste-status[role=alert] p"));
    }

    // AC2: a failed analysis says why and offers a retry. The retry starts the same document again, nothing is sent
    // anew, and the page follows it until its topics are there. Works after a reload too, the page needs no text.
    [Fact]
    public void FailedAnalysis_ShowsTheReason_AndRetryStartsTheSameDocumentAgain()
    {
        var failed = Document(DocumentStatus.Failed) with { FailureReason = "Die KI war gerade nicht erreichbar." };
        var material = new FakeLearningMaterial()
            .Documents(failed)
            .Documents(Document(DocumentStatus.Ready))
            .Topics()
            .Topics(NewTopic)
            .Retry(CallOutcome<DocumentInfo>.Ok(Document(DocumentStatus.Uploaded)));
        var page = RenderPage(material);

        Assert.Contains("hat nicht geklappt", Status(page));
        Assert.Contains("Die KI war gerade nicht erreichbar.", Status(page));
        var retry = page.Find("button.button:not([type=submit])");
        Assert.Equal("Erneut analysieren", retry.TextContent.Trim());

        retry.Click();

        Assert.Equal([Newest], material.Retried);
        Assert.Empty(material.Pasted);
        page.WaitForAssertion(() => Assert.Contains("sind da", Status(page)), Wait);
    }

    // #307: what Content names as the reason, the monthly limit or the paused AI, shows word for word with the retry.
    [Theory]
    [InlineData("Das KI-Kontingent für diesen Monat ist aufgebraucht. Versuch es im nächsten Monat noch einmal.")]
    [InlineData("KI derzeit pausiert. Versuch es später noch einmal.")]
    public void FailedForALimit_ShowsTheReasonAsItIs_WithTheRetry(string reason)
    {
        var material = new FakeLearningMaterial().Documents(Document(DocumentStatus.Failed) with { FailureReason = reason });

        var page = RenderPage(material);

        Assert.Equal(reason, page.Find("[role=status] .material-failed .notice-body > p:not(.notice-title)").TextContent);
        Assert.Equal("Erneut analysieren", page.Find("button.button:not([type=submit])").TextContent.Trim());
    }

    // #307: a limit on the new try says why in the status region, without a trace, and the button stays for later.
    [Theory]
    [InlineData("KI derzeit pausiert. Versuch es später noch einmal.", "KI derzeit pausiert. Versuch es später noch einmal.")]
    [InlineData(null, FeedbackTexts.Limit.Reached)]
    public void RetryLimited_SaysWhy_AndKeepsTheButton(string? sentence, string shown)
    {
        var material = new FakeLearningMaterial()
            .Documents(Document(DocumentStatus.Failed))
            .Retry(new CallOutcome<DocumentInfo>(CallResult.Limited, Messages: sentence is null ? [] : [sentence]));
        var page = RenderPage(material);

        page.Find("button.button:not([type=submit])").Click();

        Assert.Equal(shown, page.Find("[role=status] .material-retry-limit.notice-warning p").TextContent);
        Assert.DoesNotContain(FeedbackTexts.Retry.NotThrough, Status(page));
        Assert.DoesNotContain("nicht erreichbar", Status(page));
        Assert.Empty(page.FindAll(".request-id"));
        Assert.Equal(1, material.DocumentCalls);
        Assert.Equal("Erneut analysieren", page.Find("button.button:not([type=submit])").TextContent.Trim());
    }

    // #307: a limit on a pasted text says why in the form's alert, as a warning without a trace, and the text stays.
    [Theory]
    [InlineData("Das KI-Kontingent für diesen Monat ist aufgebraucht. Versuch es im nächsten Monat noch einmal.", "Das KI-Kontingent für diesen Monat ist aufgebraucht. Versuch es im nächsten Monat noch einmal.")]
    [InlineData(null, FeedbackTexts.Limit.Reached)]
    public void PasteLimited_SaysWhy_AndKeepsTheText(string? sentence, string shown)
    {
        var material = new FakeLearningMaterial()
            .Paste(new CallOutcome<DocumentInfo>(CallResult.Limited, Messages: sentence is null ? [] : [sentence]));
        var page = RenderPage(material);
        page.Confirm();

        page.Find("#paste-title").Input("Skript");
        page.Find("#paste-text").Change("Mein Text");
        page.Find("form").Submit();

        Assert.Equal(shown, page.Find(".paste-status[role=alert] .notice-warning p").TextContent);
        Assert.DoesNotContain("nicht erreichbar", page.Find(".paste-status[role=alert]").TextContent);
        Assert.Empty(page.FindAll(".request-id"));
        Assert.Equal("Mein Text", page.Find("#paste-text").GetAttribute("value"));
        Assert.Equal("Skript", page.Find("#paste-title").GetAttribute("value"));
    }

    // The analysis runs again already, from another tab say: the page shows the newest state instead of an error.
    [Fact]
    public void RetryThatIsNotNeeded_FollowsTheNewestState()
    {
        var material = new FakeLearningMaterial()
            .Documents(Document(DocumentStatus.Failed))
            .Documents(Document(DocumentStatus.Analyzing))
            .Retry(CallOutcome<DocumentInfo>.Failed(TraceId));
        var page = RenderPage(material);

        page.Find("button.button:not([type=submit])").Click();

        Assert.Contains("wird analysiert", Status(page));
        Assert.Empty(page.FindAll(".request-id"));
    }

    // A retry that did not get through leaves the document failed and says so, with the trace.
    [Fact]
    public void RetryNotThrough_SaysSo_AndNamesTheTrace()
    {
        var material = new FakeLearningMaterial()
            .Documents(Document(DocumentStatus.Failed))
            .Retry(CallOutcome<DocumentInfo>.Failed(TraceId));
        var page = RenderPage(material);

        page.Find("button.button:not([type=submit])").Click();

        Assert.Contains("hat nicht geklappt", Status(page));
        Assert.Contains("Der neue Versuch ließ sich gerade nicht starten.", Status(page));
        Assert.Equal(TraceId, page.Find("[role=status] .request-id code").TextContent);
        Assert.Equal("Erneut analysieren", page.Find("button.button:not([type=submit])").TextContent.Trim());
    }

    [Fact]
    public async Task AnalysisTakingLong_SaysSo_AndWaitingOnFollowsAgain()
    {
        var material = new FakeLearningMaterial()
            .Documents(Document(DocumentStatus.Analyzing))
            .Topics();
        var page = RenderPage(material);

        page.WaitForAssertion(() => Assert.Contains("dauert länger als gedacht", Status(page)), Wait);
        var calls = material.DocumentCalls;

        // The click may come while the page still renders the end of its polling, so it waits for its handler.
        await page.Find("button.button:not([type=submit])").ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());

        Assert.Contains("wird analysiert", Status(page));
        page.WaitForAssertion(() => Assert.True(material.DocumentCalls > calls), Wait);
    }

    [Fact]
    public void LoadNotThrough_ShowsAHint_AndLoadsAgainOnRetry()
    {
        var material = new FakeLearningMaterial()
            .Documents(CallOutcome<IReadOnlyList<DocumentInfo>>.Failed(TraceId))
            .Documents(Document(DocumentStatus.Ready))
            .Topics(NewTopic);
        var page = RenderPage(material);

        Assert.Contains("Der Stand ließ sich gerade nicht laden.", Status(page));
        Assert.Equal(TraceId, page.Find("[role=status] .request-id code").TextContent);

        page.Find("button.button:not([type=submit])").Click();

        page.WaitForAssertion(() => Assert.Contains("Photosynthese", page.Find(".topic-list").TextContent), Wait);
    }

    // #325: connection back mid-analysis, the state returns without a click
    [Fact]
    public void PollNotThrough_SaysSo_AndGoesOnByItself_WhenTheConnectionIsBack()
    {
        UsePolling(TimeSpan.FromMinutes(1));
        var material = new FakeLearningMaterial()
            .Documents(Document(DocumentStatus.Analyzing))
            .Documents(CallOutcome<IReadOnlyList<DocumentInfo>>.Failed(TraceId))
            .Documents(CallOutcome<IReadOnlyList<DocumentInfo>>.Failed(TraceId))
            .Documents(Document(DocumentStatus.Ready))
            .Topics(NewTopic);
        var page = RenderPage(material);

        page.WaitForAssertion(() => Assert.Contains(FeedbackTexts.Connection.BackOnline, Status(page)), Wait);
        Assert.Contains("sind da", Status(page));
        Assert.Empty(page.FindAll(".connection-problem"));
    }

    [Fact]
    public void PollNotThrough_ShowsTheHint_WithARetry_AndKeepsItsFirstTrace()
    {
        UsePolling(TimeSpan.FromMinutes(1));
        var material = new FakeLearningMaterial()
            .Documents(Document(DocumentStatus.Analyzing))
            .Documents(CallOutcome<IReadOnlyList<DocumentInfo>>.Failed(TraceId))
            .Documents(CallOutcome<IReadOnlyList<DocumentInfo>>.Failed("0af7651916cd43dd8448eb211c80319c"));
        var page = RenderPage(material);

        page.WaitForAssertion(() => Assert.True(material.DocumentCalls >= 4), Wait);

        var status = Status(page);
        Assert.Contains(FeedbackTexts.Material.LoadFailed, status);
        Assert.Contains(FeedbackTexts.Connection.StillAsking, status);
        Assert.Contains(FeedbackTexts.Connection.Advice, status);
        Assert.Equal(TraceId, page.Find("[role=status] .request-id code").TextContent);
        Assert.Equal(FeedbackTexts.Connection.Retry, page.Find(".state-actions button").TextContent.Trim());
        // form and list stay, nothing typed gets lost
        Assert.Single(page.FindAll("form"));
        Assert.Single(page.FindAll(".material-list"));
    }

    // the analysis limit ends the asking even while offline
    [Fact]
    public async Task PollNotThrough_StopsAtTheLimit()
    {
        UsePolling(TimeSpan.FromMilliseconds(100));
        var material = new FakeLearningMaterial()
            .Documents(Document(DocumentStatus.Analyzing))
            .Documents(CallOutcome<IReadOnlyList<DocumentInfo>>.Failed(TraceId));
        var page = RenderPage(material);

        page.WaitForAssertion(() => Assert.Contains(FeedbackTexts.Material.LoadFailed, Status(page)), Wait);
        page.WaitForAssertion(() => Assert.DoesNotContain(FeedbackTexts.Connection.StillAsking, Status(page)), Wait);
        Assert.True(material.DocumentCalls > 2);
        var calls = material.DocumentCalls;
        await Task.Delay(300, Xunit.TestContext.Current.CancellationToken);

        Assert.Equal(calls, material.DocumentCalls);
        Assert.Contains(FeedbackTexts.Material.LoadFailed, Status(page));
    }

    // a retry after the first load keeps the form and the chosen file on screen
    [Fact]
    public void Retry_KeepsTheForm_WhileItLoads()
    {
        var material = new FakeLearningMaterial()
            .Documents(CallOutcome<IReadOnlyList<DocumentInfo>>.Failed(TraceId))
            .Documents(Document(DocumentStatus.Ready))
            .Topics(NewTopic);
        var page = RenderPage(material);
        page.Find("#paste-title").Input("Kapitel 3");
        page.Find("#paste-text").Change("Mein Text");

        material.ListGate = new TaskCompletionSource();
        page.Find(".state-actions button").Click();

        Assert.Contains("Wird geladen", Status(page));
        Assert.Single(page.FindAll("#upload-file"));
        Assert.Equal("Mein Text", page.Find("#paste-text").GetAttribute("value"));

        material.ListGate.SetResult();

        page.WaitForAssertion(() => Assert.Contains("Photosynthese", page.Find(".topic-list").TextContent), Wait);
        Assert.Equal("Kapitel 3", page.Find("#paste-title").GetAttribute("value"));
        Assert.Equal("Mein Text", page.Find("#paste-text").GetAttribute("value"));
    }

    private void UsePolling(TimeSpan limit) =>
        Services.AddSingleton(new RetryTiming(
            Interval: TimeSpan.FromMilliseconds(10),
            SlowInterval: TimeSpan.FromMilliseconds(10),
            SlowAfter: TimeSpan.FromMinutes(1),
            AnalysisLimit: limit)
        {
            RetryCap = TimeSpan.FromMilliseconds(20),
        });

    // The login ran out. The shell says it and leads to the login (SessionExpiryTests), the page adds no second hint.
    [Fact]
    public void SignedOut_LeavesTheHintToTheShell()
    {
        var page = RenderPage(new FakeLearningMaterial().Documents(CallOutcome<IReadOnlyList<DocumentInfo>>.SignedOut));

        Assert.Equal("", Status(page).Trim());
        // The form stays, so a text typed but not sent is still there (#218).
        Assert.Single(page.FindAll("form"));
        Assert.Empty(page.FindAll(".topic-list"));
    }

    // Leaving the page ends the asking.
    [Fact]
    public async Task LeavingThePage_StopsAsking()
    {
        Services.AddSingleton(new RetryTiming(
            TimeSpan.FromMilliseconds(20), TimeSpan.FromMilliseconds(20), TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1)));
        var material = new FakeLearningMaterial().Documents(Document(DocumentStatus.Analyzing));
        var page = RenderPage(material);
        page.WaitForAssertion(() => Assert.True(material.DocumentCalls >= 2), Wait);

        await DisposeComponentsAsync();
        var calls = material.DocumentCalls;
        await Task.Delay(200, Xunit.TestContext.Current.CancellationToken);

        Assert.InRange(material.DocumentCalls, calls, calls + 1);
    }

    // Titles and topics come from the user and the analysis: text, never markup.
    [Fact]
    public void TitlesAndTopics_AreText()
    {
        var material = new FakeLearningMaterial()
            .Documents(Document(DocumentStatus.Ready) with { Title = "<b>fett</b>" })
            .Topics(new TopicInfo(Guid.NewGuid(), "<script>x()</script>", [], Newest));

        var page = RenderPage(material);

        Assert.Empty(page.FindAll("[role=status] b"));
        Assert.Empty(page.FindAll("script"));
        Assert.Equal("<script>x()</script>", Name(page.Find(".topic-list li")));
    }

    [Fact]
    public void WhilePrerendering_NothingIsAsked_AndThePageSaysItIsLoading()
    {
        var material = new FakeLearningMaterial();
        Services.AddSingleton<ILearningMaterial>(material);
        SetRendererInfo(new RendererInfo("Static", isInteractive: false));

        var page = Render<Topics>();

        Assert.Equal("Themen", page.Find("h1").TextContent);
        Assert.Equal("Wird geladen …", page.Find("[role=status] .loading").TextContent);
        Assert.Equal(0, material.DocumentCalls);
    }

    private IRenderedComponent<Topics> RenderPage(FakeLearningMaterial material)
    {
        Services.AddSingleton<ILearningMaterial>(material);
        JSInterop.Mode = JSRuntimeMode.Loose;
        SetRendererInfo(new RendererInfo("WebAssembly", isInteractive: true));
        return Render<Topics>();
    }

    private static string Status(IRenderedComponent<Topics> page) => page.Find("[role=status]").TextContent;

    // The topic's own name, without its subtopics.
    private static string Name(AngleSharp.Dom.IElement item) =>
        item.QuerySelector(".topic-row-name")!.TextContent;

    private static DocumentInfo Document(DocumentStatus status, Guid? id = null) =>
        new(id ?? Newest, "Skript Bio", status, Created);
}