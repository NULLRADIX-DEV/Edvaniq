using AngleSharp.Dom;

using Bunit;
using Bunit.TestDoubles;

using Edvaniq.Client.Core;
using Edvaniq.Client.UI.Feedback;
using Edvaniq.Client.UI.Pages;

using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Client.UnitTests;

// #533: a document goes after a warning, and its topics follow
public sealed class MaterialDeletionTests : BunitContext
{
    private const string TraceId = "4bf92f3577b34da6a3ce929d0e0e4736";
    private const string Full = "Dieses Lernziel hat schon 10 Dokumente. Lösche eines, das du nicht mehr brauchst, oder lege ein neues Lernziel an.";

    // Polling runs on real time, a busy runner needs a while.
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

    private static readonly RetryTiming Timing = new(
        Interval: TimeSpan.FromMilliseconds(10),
        SlowInterval: TimeSpan.FromMilliseconds(10),
        SlowAfter: TimeSpan.FromMilliseconds(20),
        AnalysisLimit: TimeSpan.FromSeconds(5))
    { TopicsFollowFor = TimeSpan.FromMilliseconds(100) };

    private static readonly DocumentInfo Script = Document("Skript", DocumentStatus.Ready);
    private static readonly DocumentInfo Notes = Document("Mitschrift", DocumentStatus.Ready);
    private static readonly TopicInfo Cells = new(Guid.NewGuid(), "Zellen", []);
    private static readonly TopicInfo Plants = new(Guid.NewGuid(), "Pflanzen", []);

    private readonly FakeReturnSignal signal = new();

    public MaterialDeletionTests()
    {
        Services.AddQuietProgress();
        Services.AddSingleton<IReturnSignal>(signal);
        Services.AddSingleton<ILearningGoals>(new FakeLearningGoals());
        Services.AddSingleton(Timing);
    }

    // AC1: word for word, and nothing goes out before the user confirms.
    [Fact]
    public void Warning_NamesWhatGoes_AndNothingIsSentYet()
    {
        var material = new FakeLearningMaterial().Documents(Script, Notes);
        var page = Open(material);
        Assert.Equal("Löschen: Skript", Items(page)[0].QuerySelector(".material-delete-open")!.GetAttribute("aria-label"));

        Ask(page, 0);

        var warning = Items(page)[0].QuerySelector(".material-delete")!;
        Assert.Equal("„Skript“ löschen?", warning.QuerySelector("h3")!.TextContent);
        Assert.Equal("Das wird mit gelöscht:", warning.QuerySelector(".notice-title")!.TextContent);
        Assert.Equal(
            ["Themen, zu denen du kein anderes Material hast", "die Fragen und Karteikarten aus diesem Material", "Zusammenfassungen, die dieses Material nutzen"],
            warning.QuerySelectorAll("li").Select(item => item.TextContent));
        Assert.Contains(
            "Bleibt ein Thema, bleibt auch dein Lernstand dazu. Fällt ein Thema weg, ist auch dein Lernstand dazu verloren. "
            + "Fügst du das Material später wieder hinzu, fängst du dort von vorn an.",
            warning.TextContent);
        Assert.Contains("Das Löschen lässt sich nicht rückgängig machen.", warning.TextContent);
        Assert.Equal(["Endgültig löschen", "Abbrechen"], warning.QuerySelectorAll("button").Select(button => button.TextContent));
        Assert.Empty(material.Deleted);
    }

    [Fact]
    public void Cancel_ClosesTheWarning_AndSendsNothing()
    {
        var material = new FakeLearningMaterial().Documents(Script, Notes);
        var page = Open(material);
        Ask(page, 0);

        page.Find(".material-delete-cancel").Click();

        Assert.Empty(page.FindAll(".material-delete"));
        Assert.Equal(2, page.FindAll(".material-delete-open").Count);
        Assert.Empty(material.Deleted);
    }

    [Fact]
    public void Escape_ClosesTheWarning_AndSendsNothing()
    {
        var material = new FakeLearningMaterial().Documents(Script, Notes);
        var page = Open(material);
        Ask(page, 0);

        page.Find(".material-delete h3").KeyDown("Escape");

        Assert.Empty(page.FindAll(".material-delete"));
        Assert.Equal(2, page.FindAll(".material-delete-open").Count);
        Assert.Empty(material.Deleted);
    }

    [Fact]
    public async Task Escape_DoesNothing_WhileTheMaterialIsDeleted()
    {
        var material = new FakeLearningMaterial().Documents(Script, Notes).Delete(CallOutcome<bool>.Ok(true));
        material.DeleteGate = new TaskCompletionSource();
        var page = Open(material);
        Ask(page, 0);
        var deleting = page.Find(".material-delete-confirm").ClickAsync();

        await page.Find(".material-delete-confirm").KeyDownAsync("Escape");

        Assert.Equal(FeedbackTexts.MaterialList.Deleting, page.Find(".material-delete-confirm").TextContent);
        material.DeleteGate.SetResult();
        await deleting;
    }

    [Fact]
    public void OnlyOneWarning_IsOpen()
    {
        var page = Open(new FakeLearningMaterial().Documents(Script, Notes));
        Ask(page, 0);

        page.Find(".material-delete-open").Click();

        Assert.Equal("„Mitschrift“ löschen?", Assert.Single(page.FindAll(".material-delete h3")).TextContent);
    }

    // AC2: the document goes at once, its topics as soon as Knowledge is through.
    [Fact]
    public async Task Deleted_LeavesTheList_AndItsTopicsFollow()
    {
        var material = new FakeLearningMaterial()
            .Documents(Script, Notes)
            .Topics(Cells, Plants).Topics(Cells, Plants).Topics(Cells, Plants).Topics(Plants)
            .Delete(CallOutcome<bool>.Ok(true));
        var page = Open(material);
        var gate = new TaskCompletionSource();
        material.TopicGate = gate;

        Ask(page, 0);
        Confirm(page);

        Assert.Equal([Script.Id], material.Deleted);
        Assert.Equal(["Mitschrift"], Titles(page));
        Assert.Equal("„Skript“ ist gelöscht. Deine Themen werden gleich aktualisiert.", page.Find(".material-deleted p").TextContent);
        Assert.Contains("Zellen", page.Find(".topic-list").TextContent);
        material.TopicGate = null;
        await page.InvokeAsync(gate.SetResult);
        page.WaitForAssertion(() => Assert.DoesNotContain("Zellen", page.Find(".topic-list").TextContent), Wait);
        Assert.Contains("Pflanzen", page.Find(".topic-list").TextContent);
        Assert.Equal(1, material.DocumentCalls);
    }

    // Asking for the topics ends by itself, also when nothing changed or nobody answers.
    [Theory]
    [InlineData(CallResult.Ok)]
    [InlineData(CallResult.Failed)]
    public async Task TopicsNotChanging_EndsQuietly(CallResult answer)
    {
        var material = new FakeLearningMaterial()
            .Documents(Script, Notes)
            .Topics(Cells)
            .Topics(new CallOutcome<IReadOnlyList<TopicInfo>>(answer, answer == CallResult.Ok ? [Cells] : null))
            .Delete(CallOutcome<bool>.Ok(true));
        var page = Open(material);

        Ask(page, 0);
        Confirm(page);

        await UntilAsync(() => material.TopicCalls == 11);
        await Task.Delay(100, Xunit.TestContext.Current.CancellationToken);
        Assert.Equal(11, material.TopicCalls);
        Assert.Contains("Zellen", page.Find(".topic-list").TextContent);
        Assert.Empty(page.FindAll(".connection-problem"));
    }

    [Fact]
    public void LastDocument_LeavesTheEmptyState()
    {
        var page = Open(new FakeLearningMaterial().Documents(Script).Delete(CallOutcome<bool>.Ok(true)));

        Ask(page, 0);
        Confirm(page);

        Assert.Empty(page.FindAll(".material-list"));
        Assert.Contains(FeedbackTexts.Plan.NoGoal, page.Find(".material-status").TextContent);
    }

    // Asked for on coming back to the page, before the deletion. Nothing cancels that call.
    [Fact]
    public async Task LateList_DoesNotBringTheDocumentBack()
    {
        Services.AddSingleton(Timing with { TopicsFollowFor = TimeSpan.Zero });
        var material = new FakeLearningMaterial()
            .Documents(Script, Notes)
            .Topics(Cells).Topics(Plants)
            .Delete(CallOutcome<bool>.Ok(true));
        var page = Open(material);
        var gate = new TaskCompletionSource();
        material.ListGate = gate;
        await page.InvokeAsync(signal.Return);
        Assert.Equal(2, material.DocumentCalls);

        Ask(page, 0);
        Confirm(page);
        Assert.Equal(["Mitschrift"], Titles(page));
        material.ListGate = null;
        await page.InvokeAsync(gate.SetResult);

        // Only the late answer brings this topic, and both lists show up together.
        page.WaitForAssertion(() => Assert.Contains("Pflanzen", page.Find(".topic-list").TextContent), Wait);
        Assert.Equal(["Mitschrift"], Titles(page));
    }

    // The analysis was started again just before, its answer comes after the deletion.
    [Fact]
    public async Task LateRetry_DoesNotBringTheDocumentBack()
    {
        var failed = Document("Kaputt", DocumentStatus.Failed);
        var material = new FakeLearningMaterial()
            .Documents(Notes, failed)
            .Retry(CallOutcome<DocumentInfo>.Ok(failed with { Status = DocumentStatus.Uploaded }))
            .Delete(CallOutcome<bool>.Ok(true));
        material.RetryGate = new TaskCompletionSource();
        var page = Open(material);
        page.Find(".material-retry").Click();

        Ask(page, 1);
        Confirm(page);
        await page.InvokeAsync(material.RetryGate.SetResult);

        await UntilAsync(() => material.TopicCalls == 11);
        Assert.Equal(["Mitschrift"], Titles(page));
    }

    // AC3: nothing came back and the document is still there. The next try works.
    [Fact]
    public void NotDeleted_SaysSo_AndASecondTryWorks()
    {
        var material = new FakeLearningMaterial()
            .Documents(Script, Notes)
            .Delete(CallOutcome<bool>.Failed(TraceId))
            .Delete(CallOutcome<bool>.Ok(true));
        var page = Open(material);
        Ask(page, 0);

        Confirm(page);

        var problem = page.Find(".material-delete-problem .connection-problem");
        Assert.Contains("„Skript“ ist noch da. Das Löschen hat nicht geklappt.", problem.TextContent);
        Assert.Contains(TraceId, problem.TextContent);
        Assert.Equal(["Skript", "Mitschrift"], Titles(page));
        Assert.Equal("Erneut versuchen", page.Find(".material-delete-confirm").TextContent);

        Confirm(page);

        Assert.Equal([Script.Id, Script.Id], material.Deleted);
        Assert.Equal(["Mitschrift"], Titles(page));
    }

    [Fact]
    public void AnswerLost_ButDeleted_CountsAsDeleted()
    {
        var page = Open(new FakeLearningMaterial().Documents(Script, Notes).Documents(Notes).Delete(CallOutcome<bool>.Failed()));
        Ask(page, 0);

        Confirm(page);

        Assert.Equal(["Mitschrift"], Titles(page));
        Assert.Contains("„Skript“ ist gelöscht.", page.Find(".material-deleted").TextContent);
    }

    [Fact]
    public void NoAnswerAtAll_SaysItIsUnclear()
    {
        var page = Open(new FakeLearningMaterial()
            .Documents(Script, Notes)
            .Documents(CallOutcome<IReadOnlyList<DocumentInfo>>.Failed())
            .Delete(CallOutcome<bool>.Failed(TraceId)));
        Ask(page, 0);

        Confirm(page);

        var problem = page.Find(".material-delete-problem").TextContent;
        Assert.Contains(
            "Wir haben keine Antwort bekommen. Vielleicht ist das Material schon gelöscht. Versuch es noch einmal, dabei kann nichts doppelt passieren.",
            problem);
        Assert.Contains(TraceId, problem);
        Assert.Equal(["Skript", "Mitschrift"], Titles(page));
        Assert.Empty(page.FindAll(".material-status .connection-problem"));
    }

    [Fact]
    public void Limit_SaysWhy_AndKeepsTheWarning()
    {
        var page = Open(new FakeLearningMaterial()
            .Documents(Script, Notes)
            .Delete(new CallOutcome<bool>(CallResult.Limited, Messages: ["Zu viele Anfragen."])));
        Ask(page, 0);

        Confirm(page);

        Assert.Contains("Zu viele Anfragen.", page.Find(".material-delete-problem").TextContent);
        Assert.Equal("Erneut versuchen", page.Find(".material-delete-confirm").TextContent);
    }

    [Fact]
    public void LoginEnded_KeepsTheDocument_AndTheTypedText()
    {
        var page = Open(new FakeLearningMaterial().Documents(Script, Notes).Delete(CallOutcome<bool>.SignedOut));
        page.Find("#paste-text").Change("Noch nicht gesendet.");
        Ask(page, 0);

        Confirm(page);

        Assert.Empty(page.FindAll(".material-list"));
        Assert.Empty(page.FindAll(".material-deleted .notice"));
        Assert.Contains(FeedbackTexts.Session.TextKept, page.Find(".material-status").TextContent);
    }

    [Fact]
    public void DoubleClick_SendsOnce()
    {
        var material = new FakeLearningMaterial().Documents(Script, Notes).Delete(CallOutcome<bool>.Ok(true));
        material.DeleteGate = new TaskCompletionSource();
        var page = Open(material);
        Ask(page, 0);

        Confirm(page);
        Assert.Equal("Wird gelöscht …", page.Find(".material-delete-confirm").TextContent);
        Assert.Empty(page.FindAll(".material-delete-cancel"));
        Confirm(page);
        page.Find(".material-delete-open").Click();

        Assert.Equal([Script.Id], material.Deleted);
        Assert.Equal("„Skript“ löschen?", page.Find(".material-delete h3").TextContent);
        material.DeleteGate.SetResult();
        page.WaitForAssertion(() => Assert.Equal(["Mitschrift"], Titles(page)), Wait);
    }

    // Deleted in another tab while the warning is open here.
    [Fact]
    public void GoneMeanwhile_ClosesTheWarning()
    {
        var material = new FakeLearningMaterial().Documents(Script, Notes).Documents(Notes);
        var page = Open(material);
        Ask(page, 0);

        signal.Return();

        page.WaitForAssertion(() => Assert.Equal(["Mitschrift"], Titles(page)), Wait);
        Assert.Contains("„Skript“ ist gelöscht.", page.Find(".material-deleted").TextContent);
        Assert.Empty(material.Deleted);
    }

    // The full goal has room again, so its refusal goes. The typed text stays.
    [Fact]
    public void FullGoal_IsForgotten_OnceThereIsRoom()
    {
        var page = Open(new FakeLearningMaterial()
            .Documents(Script, Notes)
            .Paste(new CallOutcome<DocumentInfo>(CallResult.Rejected, Messages: [Full]))
            .Delete(CallOutcome<bool>.Ok(true)));
        page.Find("#material-confirm").Change(true);
        page.Find("#paste-text").Change("Ein neuer Text.");
        page.Find("form.paste-form").Submit();
        Assert.Contains(Full, page.Find(".material-form-message").TextContent);

        Ask(page, 0);
        Confirm(page);

        Assert.Empty(page.FindAll(".material-form-message"));
        Assert.Equal("Ein neuer Text.", page.Find("#paste-text").GetAttribute("value"));
    }

    [Fact]
    public void Title_IsText()
    {
        var page = Open(new FakeLearningMaterial().Documents(Script with { Title = "<b>fett</b>" }).Delete(CallOutcome<bool>.Ok(true)));

        Ask(page, 0);
        Assert.Equal("„<b>fett</b>“ löschen?", page.Find(".material-delete h3").TextContent);
        Confirm(page);

        Assert.Contains("„<b>fett</b>“ ist gelöscht.", page.Find(".material-deleted").TextContent);
        Assert.Empty(page.FindAll("b"));
    }

    private IRenderedComponent<Topics> Open(FakeLearningMaterial material)
    {
        Services.AddSingleton<ILearningMaterial>(material);
        JSInterop.Mode = JSRuntimeMode.Loose;
        SetRendererInfo(new RendererInfo("WebAssembly", isInteractive: true));
        return Render<Topics>();
    }

    // Not every call renders the page, so bUnit's own wait would miss some.
    private static async Task UntilAsync(Func<bool> done)
    {
        for (var waited = TimeSpan.Zero; !done() && waited < Wait; waited += TimeSpan.FromMilliseconds(10))
        {
            await Task.Delay(10, Xunit.TestContext.Current.CancellationToken);
        }

        Assert.True(done());
    }

    private static void Ask(IRenderedComponent<Topics> page, int index) => Items(page)[index].QuerySelector(".material-delete-open")!.Click();

    private static void Confirm(IRenderedComponent<Topics> page) => page.Find(".material-delete-confirm").Click();

    private static IReadOnlyList<IElement> Items(IRenderedComponent<Topics> page) => page.FindAll(".material-list > li");

    private static IEnumerable<string> Titles(IRenderedComponent<Topics> page) => page.FindAll(".material-item-title").Select(title => title.TextContent);

    private static DocumentInfo Document(string title, DocumentStatus status) => new(Guid.NewGuid(), title, status, DateTimeOffset.UnixEpoch);
}