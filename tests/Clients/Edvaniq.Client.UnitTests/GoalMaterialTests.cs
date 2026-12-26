using Bunit;
using Bunit.TestDoubles;

using Edvaniq.Client.Core;
using Edvaniq.Client.UI.Feedback;
using Edvaniq.Client.UI.Pages;

using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Client.UnitTests;

// #532: the topics page shows the material of one goal, and new material goes there
public sealed class GoalMaterialTests : BunitContext
{
    // Word for word what Content answers.
    private const string Duplicate = "Dieses Material hast du in diesem Lernziel schon.";
    private const string Full = "Dieses Lernziel hat schon 10 Dokumente. Lösche eines, das du nicht mehr brauchst, oder lege ein neues Lernziel an.";
    private const string Gone = "Dieses Lernziel gibt es nicht. Wähle eines deiner Lernziele aus.";

    private static readonly LearningGoalInfo Bio = Goal("Biologie", inPlan: true);
    private static readonly LearningGoalInfo Csharp = Goal("C# lernen", inPlan: false);

    private static readonly DocumentInfo BioScript = Document("Zellen", Bio.Id);
    private static readonly DocumentInfo CsharpScript = Document("Schleifen", Csharp.Id);
    private static readonly DocumentInfo OldScript = Document("Altes Skript", null);
    private static readonly DocumentInfo StrayScript = Document("Verirrt", Guid.NewGuid()) with
    {
        Status = DocumentStatus.Failed,
        FailureReason = "Die KI war gerade nicht erreichbar.",
    };

    private readonly FakeLearningGoals goals = new();
    private readonly FakeReturnSignal signal = new();

    private readonly FakeLearningMaterial material = new FakeLearningMaterial()
        .Documents(CsharpScript, BioScript)
        .Topics(Topic("Mitose", Bio.Id), Topic("For", Csharp.Id));

    public GoalMaterialTests()
    {
        Services.AddQuietProgress();
        Services.AddSingleton<ILearningGoals>(goals);
        Services.AddSingleton<IReturnSignal>(signal);
        JSInterop.Mode = JSRuntimeMode.Loose;
    }

    private BunitNavigationManager Navigation => Services.GetRequiredService<BunitNavigationManager>();

    private string Address => Navigation.ToBaseRelativePath(Navigation.Uri);

    // AC1: only what belongs to the goal.
    [Fact]
    public void ChosenGoal_ShowsOnlyItsMaterialAndTopics()
    {
        var page = Open($"themen?lernziel={Csharp.Id}");

        Assert.Equal(["Schleifen"], Titles(page));
        Assert.Contains("For", page.Find(".topic-list").TextContent);
        Assert.DoesNotContain("Mitose", page.Markup);
        Assert.Equal(["Biologie", "C# lernen"], page.FindAll("#material-goal option").Select(option => option.TextContent));
        Assert.Equal(Csharp.Id.ToString(), page.Find("#material-goal").GetAttribute("value"));
        Assert.Equal(FeedbackTexts.Material.GoalHint, page.Find("#material-goal-hint").TextContent);
        Assert.Equal($"themen/verzeichnis?lernziel={Csharp.Id}", page.Find(".material-directory").GetAttribute("href"));
        Assert.Empty(page.FindAll(".material-loose"));
    }

    [Fact]
    public void WithoutAGoalInTheAddress_ShowsTheOneInThePlan()
    {
        var page = Open("themen");

        Assert.Equal(["Zellen"], Titles(page));
        Assert.Equal("themen", Address);
    }

    [Fact]
    public void AnotherChoice_ChangesTheAddress_AndKeepsTheTypedText()
    {
        var page = Open("themen");
        page.Find("#paste-title").Input("Entwurf");
        page.Find("#paste-text").Change("Noch nicht gesendet.");

        page.Find("#material-goal").Change(Csharp.Id.ToString());

        Assert.Equal($"themen?lernziel={Csharp.Id}", Address);
        Assert.False(Navigation.History.First().Options.ReplaceHistoryEntry);
        Assert.Equal(["Schleifen"], Titles(page));
        Assert.Equal("Entwurf", page.Find("#paste-title").GetAttribute("value"));
        Assert.Equal("Noch nicht gesendet.", page.Find("#paste-text").GetAttribute("value"));
    }

    [Fact]
    public void Back_ShowsTheGoalBefore()
    {
        var page = Open($"themen?lernziel={Bio.Id}");
        page.Find("#material-goal").Change(Csharp.Id.ToString());

        Navigation.NavigateTo($"themen?lernziel={Bio.Id}");

        Assert.Equal(["Zellen"], Titles(page));
        Assert.Equal(Bio.Id.ToString(), page.Find("#material-goal").GetAttribute("value"));
    }

    // A goal of someone else or a broken one never reaches Content.
    [Theory]
    [InlineData("11111111-2222-4333-8444-555555555555")]
    [InlineData("kaputt")]
    public void GoalNotOfTheUser_GivesTheFirst_AndCorrectsTheAddress(string asked)
    {
        material.Paste(Ok(BioScript));
        var page = Open($"themen?lernziel={asked}");

        Assert.Equal($"themen?lernziel={Bio.Id}", Address);
        Assert.True(Navigation.History.First().Options.ReplaceHistoryEntry);
        Assert.Equal(["Zellen"], Titles(page));

        Paste(page);

        Assert.Equal([Bio.Id], material.Goals);
    }

    // AC2: text and file go to the goal on show, and its list has them right away.
    [Fact]
    public async Task NewMaterial_GoesToTheChosenGoal()
    {
        material.Paste(Ok(Document("Eingefügt", Csharp.Id))).Upload(Ok(Document("Hochgeladen", Csharp.Id)));
        var page = Open($"themen?lernziel={Csharp.Id}");

        Paste(page);
        await UploadAsync(page);

        Assert.Equal([Csharp.Id, Csharp.Id], material.Goals);
        Assert.Equal(["Hochgeladen", "Eingefügt", "Schleifen"], Titles(page));
    }

    // The goal at the click counts, whatever the address says before the answer.
    [Fact]
    public void WhileATextIsSent_AnotherGoalDoesNotChangeTheTarget()
    {
        material.Paste(Ok(Document("Eingefügt", Bio.Id)));
        material.PasteGate = new TaskCompletionSource();
        var page = Open($"themen?lernziel={Bio.Id}");
        Paste(page);
        Assert.True(page.Find("#material-goal").HasAttribute("disabled"));

        Navigation.NavigateTo($"themen?lernziel={Csharp.Id}");
        material.PasteGate.SetResult();

        page.WaitForAssertion(() => Assert.False(page.Find("#material-goal").HasAttribute("disabled")));
        Assert.Equal([Bio.Id], material.Goals);
        Assert.Equal(["Schleifen"], Titles(page));
        page.Find("#material-goal").Change(Bio.Id.ToString());
        page.WaitForAssertion(() => Assert.Equal(["Eingefügt", "Zellen"], Titles(page)));
    }

    [Fact]
    public async Task WhileAFileIsSent_AnotherGoalDoesNotChangeTheTarget()
    {
        material.Upload(Ok(Document("Hochgeladen", Bio.Id)));
        material.UploadGate = new TaskCompletionSource();
        var page = Open($"themen?lernziel={Bio.Id}");
        var sending = UploadAsync(page);
        page.WaitForAssertion(() => Assert.Single(material.Goals));
        Assert.True(page.Find("#material-goal").HasAttribute("disabled"));

        Navigation.NavigateTo($"themen?lernziel={Csharp.Id}");
        material.UploadGate.SetResult();
        await sending;

        Assert.Equal([Bio.Id], material.Goals);
        Assert.Equal(["Schleifen"], Titles(page));
        page.Find("#material-goal").Change(Bio.Id.ToString());
        page.WaitForAssertion(() => Assert.Equal(["Hochgeladen", "Zellen"], Titles(page)));
    }

    // AC3: Content's sentence as it is, the text stays, and it doesn't follow to another goal.
    [Theory]
    [InlineData(Duplicate)]
    [InlineData(Full)]
    [InlineData(Gone)]
    public async Task Refused_SaysContentsSentence_ForTextAndFile(string sentence)
    {
        var refused = new CallOutcome<DocumentInfo>(CallResult.Rejected, Messages: [sentence]);
        material.Paste(refused).Upload(refused);
        var page = Open($"themen?lernziel={Csharp.Id}");

        Paste(page);
        await UploadAsync(page);

        Assert.Equal([sentence], page.FindAll(".material-form-message p").Select(line => line.TextContent));
        Assert.Contains(sentence, page.Find(".material-upload-message").TextContent);
        Assert.Equal("Ein Text.", page.Find("#paste-text").GetAttribute("value"));

        page.Find("#material-goal").Change(Bio.Id.ToString());

        Assert.DoesNotContain(sentence, page.Markup);
        Assert.Equal("Ein Text.", page.Find("#paste-text").GetAttribute("value"));
    }

    [Fact]
    public void GoalWithoutMaterial_LeadsToBothForms()
    {
        var empty = Goal("Chemie", inPlan: false);
        goals.List(Bio, empty);
        var page = Open($"themen?lernziel={empty.Id}");

        var status = page.Find(".material-status").TextContent;
        Assert.Contains(FeedbackTexts.Material.GoalEmpty, status);
        Assert.Contains(FeedbackTexts.Material.GoalEmptyHint, status);
        Assert.False(page.Find("#material-add").HasAttribute("hidden"));
        Assert.Empty(page.FindAll("#material-add-toggle"));
        Assert.Equal((false, true), Hidden(page));

        page.Find("#material-kind-file").Change(true);

        Assert.Equal((true, false), Hidden(page));
        Assert.Equal($"themen/verzeichnis?lernziel={empty.Id}&neu=1", page.Find(".material-new-topic").GetAttribute("href"));

        static (bool Text, bool File) Hidden(IRenderedComponent<Topics> page) =>
            (page.Find("#paste-form").HasAttribute("hidden"), page.Find(".upload-form").HasAttribute("hidden"));
    }

    // Older than the default goal or of a goal that is gone, it shows whatever goal is chosen.
    [Fact]
    public void MaterialWithoutAGoal_StandsApart_AtEveryGoal()
    {
        var page = Open(
            $"themen?lernziel={Bio.Id}",
            new FakeLearningMaterial()
                .Documents(BioScript, StrayScript, OldScript)
                .Topics(Topic("Mitose", Bio.Id), Topic("Altes Thema", Guid.Empty), Topic("Noch eins", null)));

        for (var goal = 0; goal < 2; goal++)
        {
            var loose = page.Find(".material-loose");
            Assert.Equal("Ohne Lernziel", loose.QuerySelector("h2")!.TextContent);
            Assert.Equal(["Verirrt", "Altes Skript"], loose.QuerySelectorAll(".material-item-title").Select(title => title.TextContent));
            Assert.Contains("Fehlgeschlagen", loose.TextContent);
            Assert.Contains(StrayScript.FailureReason!, loose.TextContent);
            Assert.NotNull(loose.QuerySelector("button.material-retry"));
            Assert.Contains("Altes Thema", loose.QuerySelector(".topic-list")!.TextContent);
            Assert.Contains("Noch eins", loose.QuerySelector(".topic-list")!.TextContent);
            page.Find("#material-goal").Change(Csharp.Id.ToString());
        }
    }

    [Fact]
    public async Task MaterialWithoutAGoal_CanBeRetried()
    {
        var own = new FakeLearningMaterial().Documents(BioScript, StrayScript).Retry(Ok(StrayScript with { Status = DocumentStatus.Ready, FailureReason = null }));
        var page = Open("themen", own);

        await page.Find(".material-loose .material-retry").ClickAsync(new());

        Assert.Equal([StrayScript.Id], own.Retried);
        Assert.Contains("Bereit", page.Find(".material-loose").TextContent);
    }

    [Fact]
    public void OneGoal_JustSaysItsName()
    {
        goals.List(Bio);
        var page = Open("themen");

        Assert.Equal("Lernziel: Biologie", page.Find(".material-goal").TextContent.Trim());
        Assert.Empty(page.FindAll("#material-goal"));
    }

    // Before the first goal everything is as it was, Content picks the default one.
    [Fact]
    public void WithoutGoals_ShowsEverything_AndNamesNoGoal()
    {
        goals.List();
        material.Paste(Ok(BioScript));
        var page = Open($"themen?lernziel={Bio.Id}");

        Assert.Equal("themen", Address);
        Assert.Empty(page.FindAll("#material-goal, .material-goal, .material-loose"));
        Assert.Equal(["Schleifen", "Zellen"], Titles(page));

        Paste(page);

        Assert.Equal([null], material.Goals);
    }

    // Without the goals nothing could be sent to the right one.
    [Fact]
    public async Task GoalsNotLoading_SaysSo_AndOffersNoForm_UntilTheyDo()
    {
        goals.List(CallOutcome<IReadOnlyList<LearningGoalInfo>>.Failed()).List(Bio, Csharp);
        var page = Open($"themen?lernziel={Csharp.Id}");

        Assert.Contains(FeedbackTexts.GoalList.LoadFailed, page.Find(".material-status").TextContent);
        Assert.Empty(page.FindAll("#paste-text, #upload-file, .material-item"));
        Assert.Equal($"themen?lernziel={Csharp.Id}", Address);

        await page.Find(".state-actions button").ClickAsync(new());

        Assert.Equal(["Schleifen"], Titles(page));
        Assert.NotNull(page.Find("#paste-text"));
    }

    [Fact]
    public void GoalsNotLoadingOnReturn_KeepsTheChosenOne()
    {
        goals.List(Bio, Csharp).List(CallOutcome<IReadOnlyList<LearningGoalInfo>>.Failed());
        var page = Open($"themen?lernziel={Csharp.Id}");

        signal.Return();

        page.WaitForAssertion(() => Assert.Equal(2, goals.ListCalls));
        Assert.Equal(["Schleifen"], Titles(page));
        Assert.Equal(Csharp.Id.ToString(), page.Find("#material-goal").GetAttribute("value"));
    }

    // #548: as soon as there are topics, also while the next text is analysed.
    [Fact]
    public void SelfAssessment_IsLinkedWithTheFirstTopics()
    {
        var page = Open($"themen?lernziel={Bio.Id}", new FakeLearningMaterial()
            .Documents(BioScript with { Status = DocumentStatus.Analyzing })
            .Topics(Topic("Mitose", Bio.Id)));

        Assert.Contains("wird analysiert", page.Find(".material-status").TextContent);
        Assert.Equal($"lernziele/{Bio.Id}/einschaetzung", page.Find(".assessment-link").GetAttribute("href"));
    }

    [Fact]
    public void SelfAssessment_IsNotLinkedWithoutTopics()
    {
        var page = Open($"themen?lernziel={Bio.Id}", new FakeLearningMaterial().Documents(BioScript).Topics(Topic("For", Csharp.Id)));

        Assert.Empty(page.FindAll(".assessment-link"));
    }

    private IRenderedComponent<Topics> Open(string address, FakeLearningMaterial? own = null)
    {
        if (!goals.HasLists)
        {
            goals.List(Bio, Csharp);
        }

        Services.AddSingleton<ILearningMaterial>(own ?? material);
        SetRendererInfo(new RendererInfo("WebAssembly", isInteractive: true));
        Navigation.NavigateTo(address);
        return Render<Topics>();
    }

    private static void Paste(IRenderedComponent<Topics> page)
    {
        page.Confirm();
        page.Find("#paste-text").Change("Ein Text.");
        page.Find(".paste-form").Submit();
    }

    private static Task UploadAsync(IRenderedComponent<Topics> page)
    {
        page.Confirm();
        page.FindComponent<InputFile>().UploadFiles(InputFileContent.CreateFromText("Ein kurzer Text.", "Notizen.txt"));
        return page.Find("#upload-send").ClickAsync(new());
    }

    private static IEnumerable<string> Titles(IRenderedComponent<Topics> page) =>
        page.FindAll("section[aria-labelledby=material-list-heading] .material-item-title").Select(title => title.TextContent);

    private static CallOutcome<DocumentInfo> Ok(DocumentInfo document) => CallOutcome<DocumentInfo>.Ok(document);

    private static LearningGoalInfo Goal(string name, bool inPlan) =>
        new(Guid.NewGuid(), LearningGoalValues.FreeLearning, name, null, null, null, "de", null, DateTime.UnixEpoch, inPlan);

    private static DocumentInfo Document(string title, Guid? goal) =>
        new(Guid.NewGuid(), title, DocumentStatus.Ready, DateTimeOffset.UnixEpoch, LearningGoalId: goal);

    private static TopicInfo Topic(string name, Guid? goal) => new(Guid.NewGuid(), name, [], LearningGoalId: goal);
}