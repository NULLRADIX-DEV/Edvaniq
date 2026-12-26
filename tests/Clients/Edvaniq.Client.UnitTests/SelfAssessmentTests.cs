using AngleSharp.Dom;

using Bunit;
using Bunit.TestDoubles;

using Edvaniq.Client.Core;
using Edvaniq.Client.UI.Feedback;
using Edvaniq.Client.UI.Pages;
using Edvaniq.Client.UI.Shell;

using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Client.UnitTests;

// #548: rate topics from 1 to 5, leave some out and go on later.
public sealed class SelfAssessmentTests : BunitContext
{
    private static readonly LearningGoalInfo Bio = new(
        Guid.NewGuid(), LearningGoalValues.FreeLearning, "Biologie", null, null, null, "de", null, DateTime.UnixEpoch);

    private static readonly Guid Cell = Guid.NewGuid();
    private static readonly Guid Core = Guid.NewGuid();
    private static readonly Guid Genetics = Guid.NewGuid();
    private static readonly Guid Evolution = Guid.NewGuid();

    private static readonly TopicInfo CellTopic = new(
        Cell, "Zelle", [new(Core, "Zellkern"), new(Guid.NewGuid(), "Versteckt", Hidden: true)], LearningGoalId: Bio.Id);

    private static readonly TopicInfo GeneticsTopic = new(Genetics, "Genetik", [], LearningGoalId: Bio.Id);

    private static readonly TopicInfo EvolutionTopic = new(Evolution, "Evolution", [], LearningGoalId: Bio.Id);

    private readonly FakeLearningGoals goals = new();
    private readonly FakeTopicDirectory directory = new();
    private readonly FakeSelfAssessments assessments = new();
    private readonly FakePlacementQuiz placement = new();
    private readonly Drafts drafts = new();
    private readonly SessionWatch watch = new();

    public SelfAssessmentTests()
    {
        goals.Loads.Enqueue(CallOutcome<LearningGoalInfo>.Ok(Bio));
        Know(
            CellTopic,
            GeneticsTopic,
            new TopicInfo(Guid.NewGuid(), "Ausgeblendet", [new(Guid.NewGuid(), "Darunter")], Hidden: true, LearningGoalId: Bio.Id),
            new TopicInfo(Guid.NewGuid(), "Anderes Lernziel", [], LearningGoalId: Guid.NewGuid()));
        drafts.Claim("ben");
        Services.AddSingleton<ILearningGoals>(goals);
        Services.AddSingleton<ITopicDirectory>(directory);
        Services.AddSingleton<ISelfAssessments>(assessments);
        Services.AddSingleton<IPlacementQuiz>(placement);
        Services.AddSingleton(drafts);
        Services.AddSingleton(watch);
        Services.AddSingleton(new RetryTiming(
            TimeSpan.FromMilliseconds(20), TimeSpan.FromMilliseconds(20), TimeSpan.FromSeconds(1), TimeSpan.FromMinutes(1))
        {
            OfferWait = TimeSpan.FromMilliseconds(100),
        });
        AddAuthorization().SetAuthorized("ben");
        JSInterop.Mode = JSRuntimeMode.Loose;
        SetRendererInfo(new RendererInfo("WebAssembly", isInteractive: true));
    }

    private BunitNavigationManager Navigation => Services.GetRequiredService<BunitNavigationManager>();

    // AC1: every button says its number and what it means, in one group per topic.
    [Fact]
    public void EachTopic_IsAGroupOfFiveNamedSteps()
    {
        var page = Open();

        Assert.Equal(["Zelle", "Zellkern Unterthema von Zelle", "Genetik"], page.FindAll("fieldset legend").Select(Text));
        var radios = page.FindAll("fieldset").First().QuerySelectorAll("input[type=radio]");
        Assert.Equal(5, radios.Length);
        Assert.Single(radios.Select(radio => radio.GetAttribute("name")).Distinct());
        Assert.Equal(15, page.FindAll("input[type=radio]").Select(radio => radio.Id).Distinct().Count());
        Assert.Equal(
            ["1, noch nie gehört", "2, schon mal gehört", "3, teilweise verstanden", "4, gut verstanden", "5, sicher beherrscht"],
            radios.Select(radio => page.Find($"label[for='{radio.Id}'] .visually-hidden").TextContent));
        Assert.Equal(FeedbackTexts.SelfAssessment.Levels, page.FindAll(".assessment-scale li").Select(Text));
        Assert.Equal(FeedbackTexts.SelfAssessment.TopicsHeading, page.Find(".assessment-part h2").TextContent);
    }

    [Fact]
    public void Saving_SendsOnlyWhatWasChosen_AndGoesOnToTheStartPage()
    {
        var page = Open();
        Choose(page, Cell, 4);
        Choose(page, Cell, 5);
        Assert.Contains("5, sicher beherrscht", page.Find(".rating-word").TextContent);

        Save(page);

        Assert.Equal(new Dictionary<Guid, int> { [Cell] = 5 }, Assert.Single(assessments.Sent));
        Assert.Equal(Navigation.BaseUri, Navigation.Uri);
    }

    // AC2: skipping sends nothing and asks nothing.
    [Fact]
    public void Skipping_IsPossibleAtTheTopAndAtTheEnd()
    {
        var page = Open();

        Assert.All(page.FindAll("a.assessment-skip"), link => Assert.Equal((FeedbackTexts.SelfAssessment.Skip, "./"), (Text(link), link.GetAttribute("href"))));
        Assert.Equal(2, page.FindAll("a.assessment-skip").Count);

        Save(page);

        Assert.Empty(assessments.Sent);
        Assert.Equal(Navigation.BaseUri, Navigation.Uri);
    }

    // #552: the short test comes next while there is one, no answer in time counts as none.
    [Theory]
    [InlineData(PlacementStatus.Available, "", "kurztest")]
    [InlineData(PlacementStatus.Started, "", "kurztest")]
    [InlineData(PlacementStatus.Unavailable, "", "")]
    [InlineData(PlacementStatus.Finished, "", "")]
    [InlineData(null, "", "")]
    [InlineData(PlacementStatus.Available, "?von=verzeichnis", "themen/verzeichnis")]
    public void AfterSaving_TheShortTestIsOffered(PlacementStatus? status, string query, string target)
    {
        placement.FindGate = status is null ? new TaskCompletionSource() : null;
        placement.Found.Enqueue(CallOutcome<PlacementQuiz>.Ok(new(status ?? PlacementStatus.Available, [])));
        var page = Open(query);
        var expected = target == "kurztest" ? PlacementTest.PathOf(Bio.Id) : SelfAssessment.NextOf(Bio.Id, query.Length > 0);
        page.WaitForAssertion(() => Assert.Equal(expected, page.Find("a.assessment-skip").GetAttribute("href")));

        Save(page);

        page.WaitForAssertion(() => Assert.Equal(new Uri(new Uri(Navigation.BaseUri), expected).ToString(), Navigation.Uri));
    }

    // #558: rating and short test hand the user back to the start page they came from
    [Theory]
    [InlineData(PlacementStatus.Available)]
    [InlineData(PlacementStatus.Unavailable)]
    public void FromTheStartPage_TheWayLeadsBackThere(PlacementStatus status)
    {
        placement.Found.Enqueue(CallOutcome<PlacementQuiz>.Ok(new(status, [])));
        var expected = status == PlacementStatus.Available
            ? PlacementTest.PathOf(Bio.Id, fromStart: true)
            : GoalStartPage.PathOf(Bio.Id, assessmentSeen: true);

        var page = Open("?von=start");

        page.WaitForAssertion(() => Assert.All(page.FindAll("a.assessment-skip"), link => Assert.Equal(expected, link.GetAttribute("href"))));
    }

    // AC2, AC3 and AC4: ratings are still there, and what is missing comes first.
    [Fact]
    public void ComingBack_ShowsTheRatings_AndTheOpenTopicsFirst()
    {
        assessments.With(new(Cell, 2, false), new(Core, null, false), new(Genetics, 4, false));

        var page = Open();

        Assert.Equal(
            [FeedbackTexts.SelfAssessment.OpenHeading, FeedbackTexts.SelfAssessment.RatedHeading],
            page.FindAll(".assessment-part h2").Select(Text));
        Assert.Equal(["Zellkern Unterthema von Zelle", "Zelle", "Genetik"], page.FindAll("fieldset legend").Select(Text));
        Assert.Equal([Name(Cell, 2), Name(Genetics, 4)], page.FindAll("input[checked]").Select(radio => radio.Id));

        Choose(page, Core, 1);
        Assert.Equal(["Zellkern Unterthema von Zelle", "Zelle", "Genetik"], page.FindAll("fieldset legend").Select(Text));
        Save(page);
        Assert.Equal([Core], Assert.Single(assessments.Sent).Keys);
    }

    [Fact]
    public void FromTheDirectory_ItLeadsBackThere()
    {
        var page = Open("?von=verzeichnis");

        Assert.All(page.FindAll("a.assessment-skip"), link => Assert.Equal(TopicDirectory.LinkToGoal(Bio.Id), link.GetAttribute("href")));
        Choose(page, Cell, 3);
        Save(page);

        Assert.EndsWith(TopicDirectory.LinkToGoal(Bio.Id), Navigation.Uri, StringComparison.Ordinal);
    }

    [Fact]
    public void LockedTopics_AreTextWithTheirRating()
    {
        assessments.With(new(Cell, 2, true), new(Core, null, true), new(Genetics, null, false));

        var page = Open();

        Assert.Equal("Genetik", Text(Assert.Single(page.FindAll("fieldset legend"))));
        Assert.Equal(
            ["Zelle Deine Einschätzung: 2, schon mal gehört", "Zellkern keine Einschätzung"],
            page.FindAll(".assessment-locked li").Select(Text));
    }

    [Fact]
    public void WithEveryTopicLocked_OnlyTheWayOnIsLeft()
    {
        assessments.With(new(Cell, 2, true), new(Core, null, true), new(Genetics, null, true));

        var page = Open();

        Assert.Empty(page.FindAll("form, input"));
        Assert.Equal(FeedbackTexts.SelfAssessment.Next, Text(page.Find(".state-actions a")));
    }

    [Fact]
    public void ATopicLockedMeanwhile_IsNamed_AndTheNextPressGoesOn()
    {
        var page = Open();
        var start = Navigation.Uri;
        assessments.Answers.Enqueue(Saved([new(Cell, null, true), new(Genetics, 4, false)]));
        Choose(page, Cell, 5);
        Choose(page, Genetics, 4);

        Save(page);

        Assert.Equal(start, Navigation.Uri);
        Assert.Equal("Zelle", Text(page.Find(".assessment-now-locked li")));
        Assert.Equal("Zelle keine Einschätzung", Text(page.Find(".assessment-locked li")));

        Save(page);

        Assert.Single(assessments.Sent);
        Assert.Equal(Navigation.BaseUri, Navigation.Uri);
    }

    // Right after taking an outline LearningEngine may not know the topics yet.
    [Fact]
    public void ATopicTooNewForLearningEngine_IsTriedOnceMoreByItself()
    {
        var page = Open();
        // the hint is gone again after 20 ms, a busy runner would miss it
        var hints = new List<string>();
        page.OnMarkupUpdated += (_, _) => hints.AddRange(page.FindAll(".assessment-waiting p").Select(hint => hint.TextContent));
        assessments.Answers.Enqueue(Saved([new(Genetics, 4, false)], Cell));
        Choose(page, Cell, 5);
        Choose(page, Genetics, 4);

        Save(page);

        page.WaitForAssertion(() => Assert.Equal(Navigation.BaseUri, Navigation.Uri), TimeSpan.FromSeconds(10));
        Assert.Contains(FeedbackTexts.SelfAssessment.StillNew, hints);
        Assert.Equal([Cell], assessments.Sent[1].Keys);
        Assert.Equal(2, assessments.Sent.Count);
    }

    [Fact]
    public void ATopicStillTooNew_KeepsItsRating_AndTheUserTriesAgain()
    {
        var page = Open();
        var start = Navigation.Uri;
        assessments.Answers.Enqueue(Saved([], Cell));
        assessments.Answers.Enqueue(Saved([], Cell));
        Choose(page, Cell, 5);

        Save(page);

        page.WaitForAssertion(() => Assert.Contains(FeedbackTexts.SelfAssessment.NotYet, page.Find(".assessment-early").TextContent));
        Assert.Equal(start, Navigation.Uri);
        Assert.Equal(Name(Cell, 5), page.Find("input[checked]").Id);

        Save(page);

        page.WaitForAssertion(() => Assert.Equal(Navigation.BaseUri, Navigation.Uri));
        Assert.Equal(3, assessments.Sent.Count);
    }

    [Fact]
    public void ATopicThatIsGone_IsNamed_AndLeavesTheList()
    {
        var page = Open();
        assessments.Answers.Enqueue(Saved([], Genetics));
        Know(CellTopic);
        Choose(page, Genetics, 5);

        Save(page);

        Assert.Equal("Genetik", Text(page.Find(".assessment-gone li")));
        Assert.Equal(2, page.FindAll("fieldset").Count);
        Assert.Single(assessments.Sent);
    }

    [Fact]
    public void MoreTopicsThanOneCallTakes_GoInSeveral()
    {
        List<TopicInfo> many = [.. Enumerable.Range(1, 130).Select(number => new TopicInfo(Guid.NewGuid(), $"Thema {number}", [], LearningGoalId: Bio.Id))];
        Know([.. many]);
        var kept = many.ToDictionary(topic => topic.Id, _ => 3);
        drafts.Keep($"{nameof(SelfAssessmentView)}:{Bio.Id}", kept);
        var page = Open();

        Save(page);

        Assert.Equal([100, 30], assessments.Sent.Select(sent => sent.Count));
        Assert.Equal(130, assessments.Sent.SelectMany(sent => sent.Keys).Distinct().Count());
    }

    [Fact]
    public void AFailedSave_KeepsTheRating()
    {
        var page = Open();
        assessments.Answers.Enqueue(CallOutcome<SavedRatings>.Failed());
        Choose(page, Cell, 5);

        Save(page);

        Assert.Contains(FeedbackTexts.SelfAssessment.SaveFailed, page.Find(".assessment-save-status").TextContent);
        Assert.Equal(Name(Cell, 5), page.Find("input[checked]").Id);
        Save(page);
        Assert.Equal(2, assessments.Sent.Count);
    }

    [Fact]
    public void ALimit_IsSaidInItsOwnWords()
    {
        var page = Open();
        assessments.Answers.Enqueue(new CallOutcome<SavedRatings>(CallResult.Limited, Messages: ["Warte einen Moment."]));
        Choose(page, Cell, 5);

        Save(page);

        Assert.Equal("Warte einen Moment.", Text(page.Find(".assessment-limited p")));
    }

    [Fact]
    public void Leaving_AsksBeforeARatingGetsLost()
    {
        var page = Open();
        var start = Navigation.Uri;
        Choose(page, Cell, 5);

        Navigation.NavigateTo("plan");

        Assert.Equal(start, Navigation.Uri);
        Assert.Contains(FeedbackTexts.SelfAssessment.LeaveHint, page.Find(".leave-question").TextContent);
        page.Find(".leave-discard").Click();
        Assert.EndsWith("/plan", Navigation.Uri, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AfterANewLogin_TheChoiceIsBack()
    {
        var page = Open();
        assessments.Answers.Enqueue(CallOutcome<SavedRatings>.SignedOut);
        Choose(page, Cell, 5);
        Save(page);
        Assert.Contains(FeedbackTexts.SelfAssessment.Kept, page.Find(".assessment-kept").TextContent);
        await DisposeComponentsAsync();

        var again = Open();

        Assert.Equal(Name(Cell, 5), again.Find("input[checked]").Id);
        Assert.Contains(FeedbackTexts.SelfAssessment.DraftBack, again.Find(".assessment-draft").TextContent);
    }

    [Fact]
    public async Task AnotherAccount_NeverSeesTheChoice()
    {
        var page = Open();
        Choose(page, Cell, 5);
        watch.Report();
        await DisposeComponentsAsync();
        drafts.Claim("jemand anderes");

        Assert.Empty(Open().FindAll("input[checked], .assessment-draft"));
    }

    // AC3: topics that come while the page is open are asked for too, at the end.
    [Fact]
    public void TopicsFromARunningAnalysis_JoinAtTheEnd()
    {
        Documents(DocumentStatus.Analyzing);
        assessments.With(new TopicRating(Cell, 2, false));
        var page = Open();
        Assert.Contains(FeedbackTexts.SelfAssessment.Analyzing, page.Find(".assessment-status").TextContent);
        Choose(page, Genetics, 4);

        // Topics first, a document is ready only once they are there
        Know(EvolutionTopic, CellTopic, GeneticsTopic);
        Documents(DocumentStatus.Ready);

        page.WaitForAssertion(() => Assert.DoesNotContain(FeedbackTexts.SelfAssessment.Analyzing, page.Find(".assessment-status").TextContent));
        Assert.Equal(["Zellkern Unterthema von Zelle", "Genetik", "Zelle", "Evolution"], page.FindAll("fieldset legend").Select(Text));
        Assert.Contains(FeedbackTexts.SelfAssessment.Added, page.Find(".assessment-more").TextContent);
        Assert.Contains(Name(Genetics, 4), page.FindAll("input[checked]").Select(radio => radio.Id));
    }

    [Fact]
    public void BeforeTheFirstTopics_ThePageWaits()
    {
        Know();
        Documents(DocumentStatus.Uploaded);
        var page = Open();
        Assert.Contains(FeedbackTexts.SelfAssessment.Waiting, page.Find(".empty-state").TextContent);
        Assert.Equal(FeedbackTexts.SelfAssessment.Skip, Text(page.Find(".state-actions a")));

        Know(CellTopic);

        page.WaitForAssertion(() => Assert.Equal(2, page.FindAll("fieldset").Count));
        Assert.DoesNotContain(FeedbackTexts.SelfAssessment.Added, page.Markup);
    }

    [Fact]
    public void WithoutTopicsAndAnalysis_ItLeadsToTheMaterial()
    {
        Know();
        Documents(DocumentStatus.Failed);

        var page = Open();

        Assert.Contains(FeedbackTexts.SelfAssessment.Empty, page.Find(".empty-state").TextContent);
        Assert.Equal(Topics.LinkTo(Bio.Id), page.Find(".state-actions a").GetAttribute("href"));
    }

    [Fact]
    public void AFailedLoad_CanBeTriedAgain()
    {
        assessments.Ratings = CallOutcome<IReadOnlyList<TopicRating>>.Failed();
        var page = Open();
        Assert.Contains(FeedbackTexts.SelfAssessment.LoadFailed, page.Find(".connection-problem").TextContent);

        assessments.With();
        page.Find(".state-actions button").Click();

        page.WaitForAssertion(() => Assert.Equal(3, page.FindAll("fieldset").Count));
    }

    [Fact]
    public void AGoalThatIsGone_IsSaid()
    {
        goals.Loads.Clear();

        var page = Open();

        Assert.Contains(FeedbackTexts.GoalEdit.Gone, page.Find(".assessment-status").TextContent);
        Assert.Equal("lernziele", page.Find(".state-actions a").GetAttribute("href"));
    }

    [Fact]
    public void ATopicName_StaysText()
    {
        Know(new TopicInfo(Cell, "<b>fett</b>", [], LearningGoalId: Bio.Id));

        var page = Open();

        Assert.Equal("<b>fett</b>", Text(page.Find("fieldset legend")));
        Assert.Empty(page.FindAll("fieldset b"));
    }

    [Theory]
    [InlineData(false, 2, "Vorwissen einschätzen (2 Themen offen)")]
    [InlineData(true, 1, "Vorwissen einschätzen (1 Thema offen)")]
    [InlineData(true, 0, "Vorwissen einschätzen")]
    public void TheLink_CountsTheOpenTopics(bool fromDirectory, int open, string text)
    {
        assessments.With([
            new TopicRating(Guid.NewGuid(), 3, false),
            new TopicRating(Guid.NewGuid(), null, true),
            .. Enumerable.Range(0, open).Select(_ => new TopicRating(Guid.NewGuid(), null, false))]);

        var link = Render<SelfAssessmentLink>(parameters => parameters
            .Add(link => link.GoalId, Bio.Id)
            .Add(link => link.Topics, open + 2)
            .Add(link => link.FromDirectory, fromDirectory)).Find("a");

        Assert.Equal(text, Text(link));
        Assert.Equal(SelfAssessment.PathOf(Bio.Id, fromDirectory), link.GetAttribute("href"));
    }

    [Fact]
    public void TheLink_CountsAgain_WithMoreTopics_AndStaysWithoutAnAnswer()
    {
        var link = Render<SelfAssessmentLink>(parameters => parameters.Add(link => link.GoalId, Bio.Id).Add(link => link.Topics, 1));
        assessments.With(new TopicRating(Cell, null, false));

        link.Render(parameters => parameters.Add(link => link.Topics, 1));
        Assert.Equal(1, assessments.ListCalls);
        link.Render(parameters => parameters.Add(link => link.Topics, 2));
        Assert.Equal("Vorwissen einschätzen (1 Thema offen)", Text(link.Find("a")));

        assessments.Ratings = CallOutcome<IReadOnlyList<TopicRating>>.Failed();
        link.Render(parameters => parameters.Add(link => link.GoalId, Guid.NewGuid()));
        Assert.Equal("Vorwissen einschätzen", Text(link.Find("a")));
    }

    private IRenderedComponent<SelfAssessment> Open(string query = "")
    {
        Navigation.NavigateTo(SelfAssessment.PathOf(Bio.Id) + query);
        var page = Render<SelfAssessment>(parameters => parameters.Add(page => page.Id, Bio.Id));
        page.WaitForAssertion(() => Assert.Empty(page.FindAll(".loading")));
        return page;
    }

    private void Know(params TopicInfo[] topics) => directory.Topics = CallOutcome<IReadOnlyList<TopicInfo>>.Ok(topics);

    private void Documents(DocumentStatus status) => directory.Documents = CallOutcome<IReadOnlyList<DocumentInfo>>.Ok(
        [new DocumentInfo(Guid.NewGuid(), "Skript", status, DateTimeOffset.UnixEpoch, LearningGoalId: Bio.Id)]);

    private static CallOutcome<SavedRatings> Saved(TopicRating[] topics, params Guid[] unknown) => CallOutcome<SavedRatings>.Ok(new(topics, unknown));

    private static string Name(Guid topic, int rating) => $"rating-{topic:N}-{rating}";

    // On the renderer, a poll in between would replace the handler just found
    private static void Choose(IRenderedComponent<SelfAssessment> page, Guid topic, int rating) =>
        page.InvokeAsync(() => page.Find("#" + Name(topic, rating)).Change(rating.ToString(System.Globalization.CultureInfo.InvariantCulture)))
            .GetAwaiter().GetResult();

    private static void Save(IRenderedComponent<SelfAssessment> page) => page.Find("form").Submit();

    private static string Text(IElement element) =>
        string.Join(' ', element.TextContent.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}