using Bunit;
using Bunit.TestDoubles;

using Edvaniq.Client.Core;
using Edvaniq.Client.UI.Feedback;
using Edvaniq.Client.UI.Pages;
using Edvaniq.Client.UI.Shell;

using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Client.UnitTests;

// #532: the directory shows all topics, or those of one goal
public sealed class GoalDirectoryTests : BunitContext
{
    private static readonly LearningGoalInfo Bio = Goal("Biologie", inPlan: true);
    private static readonly LearningGoalInfo Csharp = Goal("C# lernen", inPlan: false);
    private static readonly LearningGoalInfo Chemistry = Goal("Chemie", inPlan: false);

    private static readonly TopicInfo Mitosis = new(Guid.NewGuid(), "Mitose", [], LearningGoalId: Bio.Id);
    private static readonly TopicInfo Loops = new(Guid.NewGuid(), "Schleifen", [], LearningGoalId: Csharp.Id);
    private static readonly TopicInfo HiddenLoops = new(Guid.NewGuid(), "Rekursion", [], Hidden: true, LearningGoalId: Csharp.Id);
    private static readonly TopicInfo Old = new(Guid.NewGuid(), "Altes Thema", [], LearningGoalId: Guid.Empty);

    private readonly FakeTopicDirectory directory = new()
    {
        Topics = CallOutcome<IReadOnlyList<TopicInfo>>.Ok([Mitosis, Loops, HiddenLoops, Old]),
        Documents = CallOutcome<IReadOnlyList<DocumentInfo>>.Ok(
            [new(Guid.NewGuid(), "Zellen", DocumentStatus.Analyzing, DateTimeOffset.UnixEpoch, LearningGoalId: Bio.Id)]),
    };

    private BunitNavigationManager Navigation => Services.GetRequiredService<BunitNavigationManager>();

    private string Address => Navigation.ToBaseRelativePath(Navigation.Uri);

    [Fact]
    public void WithoutAGoal_ShowsAllTopics()
    {
        var page = Open("themen/verzeichnis");

        Assert.Equal(["Mitose", "Schleifen", "Altes Thema"], Names(page));
        Assert.Equal(
            [FeedbackTexts.TopicDirectory.AllGoals, "Biologie", "C# lernen", "Chemie"],
            page.FindAll("#directory-goal option").Select(option => option.TextContent));
        Assert.Equal("", page.Find("#directory-goal").GetAttribute("value"));
    }

    [Fact]
    public void OneGoal_ShowsOnlyItsTopics_HiddenOnesToo()
    {
        var page = Open($"themen/verzeichnis?lernziel={Csharp.Id}");

        Assert.Equal(["Schleifen"], Names(page));
        Assert.Contains("Rekursion", page.Find(".directory-hidden").TextContent);
        Assert.Equal(Csharp.Id.ToString(), page.Find("#directory-goal").GetAttribute("value"));
        Assert.Equal(Csharp.Id.ToString(), page.Find("#topic-add-goal").GetAttribute("value"));
    }

    [Fact]
    public void Choice_ChangesTheAddress_AndBackToAll()
    {
        var page = Open("themen/verzeichnis");

        page.Find("#directory-goal").Change(Bio.Id.ToString());

        Assert.Equal($"themen/verzeichnis?lernziel={Bio.Id}", Address);
        Assert.Equal(["Mitose"], Names(page));
        Assert.Empty(page.FindAll(".directory-hidden"));

        page.Find("#directory-goal").Change("");

        Assert.Equal("themen/verzeichnis", Address);
        Assert.Equal(["Mitose", "Schleifen", "Altes Thema"], Names(page));
    }

    // The analysis of another goal's text has nothing to do with it.
    [Fact]
    public void GoalWithoutTopics_LeadsToItsMaterial()
    {
        var page = Open($"themen/verzeichnis?lernziel={Chemistry.Id}");

        Assert.Contains(FeedbackTexts.Material.GoalEmpty, page.Find(".directory-status").TextContent);
        var link = page.Find(".state-actions a");
        Assert.Equal(($"themen?lernziel={Chemistry.Id}", FeedbackTexts.TopicDirectory.AddMaterial), (link.GetAttribute("href"), link.TextContent));
    }

    [Theory]
    [InlineData("11111111-2222-4333-8444-555555555555")]
    [InlineData("kaputt")]
    public void GoalNotOfTheUser_ShowsAll_AndCorrectsTheAddress(string asked)
    {
        var page = Open($"themen/verzeichnis?lernziel={asked}");

        Assert.Equal(["Mitose", "Schleifen", "Altes Thema"], Names(page));
        Assert.Equal("themen/verzeichnis", Address);
        Assert.True(Navigation.History.First().Options.ReplaceHistoryEntry);
    }

    [Fact]
    public void LinkToATopic_KeepsTheGoal()
    {
        var page = Open($"themen/verzeichnis?thema={Loops.Id}&lernziel={Csharp.Id}");

        Assert.Equal($"themen/verzeichnis?lernziel={Csharp.Id}", Address);
        Assert.Equal("Schleifen", page.Find("button.disclosure[aria-expanded=true]").TextContent.Trim());
    }

    // #562: only for a goal of free learning without material.
    [Fact]
    public void GoalWithoutMaterial_OffersAnOutline()
    {
        var page = Open($"themen/verzeichnis?lernziel={Chemistry.Id}");

        Assert.Contains(FeedbackTexts.Outline.EntryHint, page.Find(".directory-outline").TextContent);
        var link = page.Find(".directory-outline a");
        Assert.Equal(($"lernziele/{Chemistry.Id}/themengeruest", FeedbackTexts.Outline.EntryLink), (link.GetAttribute("href"), link.TextContent));

        page.Find("#directory-goal").Change(Bio.Id.ToString());
        Assert.Empty(page.FindAll(".directory-outline"));
        page.Find("#directory-goal").Change("");
        Assert.Empty(page.FindAll(".directory-outline"));
    }

    [Fact]
    public void GoalWithLessons_LeadsToThem()
    {
        directory.Documents = CallOutcome<IReadOnlyList<DocumentInfo>>.Ok(
            [new(Guid.NewGuid(), "Atome", DocumentStatus.Ready, DateTimeOffset.UnixEpoch, Origin: DocumentOrigins.Synthetic, LearningGoalId: Chemistry.Id)]);

        var page = Open($"themen/verzeichnis?lernziel={Chemistry.Id}");

        var link = page.Find(".directory-outline a");
        Assert.Equal(($"lernziele/{Chemistry.Id}/themengeruest", FeedbackTexts.Outline.LessonsLink), (link.GetAttribute("href"), link.TextContent));
    }

    // #548: a goal has to be chosen, and the page there leads back here.
    [Fact]
    public void SelfAssessment_IsLinkedForTheChosenGoal()
    {
        Services.AddSingleton<ISelfAssessments>(new FakeSelfAssessments().With(new TopicRating(Loops.Id, null, false)));
        var page = Open("themen/verzeichnis");
        Assert.Empty(page.FindAll(".assessment-link"));

        page.Find("#directory-goal").Change(Csharp.Id.ToString());

        var link = page.Find(".assessment-link");
        Assert.Equal($"lernziele/{Csharp.Id}/einschaetzung?von=verzeichnis", link.GetAttribute("href"));
        Assert.Equal("Vorwissen einschätzen (1 Thema offen)", link.TextContent);
    }

    private IRenderedComponent<TopicDirectory> Open(string address)
    {
        var progress = new FakeLearningProgress();
        Services.AddSingleton<ITopicDirectory>(directory);
        Services.AddSingleton<ITopicEntries>(new FakeTopicEntries());
        Services.AddSingleton<ICards>(new FakeCards());
        Services.AddSingleton<ICardRequests>(new FakeCardRequests());
        Services.AddSingleton<ILearningGoals>(new FakeLearningGoals().List(Bio, Csharp, Chemistry));
        Services.AddSingleton<ILearningProgress>(progress);
        Services.AddSingleton(new AnswerSync(progress));
        JSInterop.Mode = JSRuntimeMode.Loose;
        SetRendererInfo(new Microsoft.AspNetCore.Components.RendererInfo("WebAssembly", isInteractive: true));
        Navigation.NavigateTo(address);
        return Render<TopicDirectory>();
    }

    // The visible topics, the hidden ones sit in a list of their own.
    private static IEnumerable<string> Names(IRenderedComponent<TopicDirectory> page) =>
        page.FindAll("button.disclosure")
            .Where(button => button.Closest(".directory-hidden") is null && button.Closest(".topic-entry") is not null)
            .Select(button => button.TextContent.Trim());

    private static LearningGoalInfo Goal(string name, bool inPlan) =>
        new(Guid.NewGuid(), LearningGoalValues.FreeLearning, name, null, null, null, "de", null, DateTime.UnixEpoch, inPlan);
}