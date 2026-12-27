using AngleSharp.Dom;

using Bunit;
using Bunit.TestDoubles;

using Edvaniq.Client.Core;
using Edvaniq.Client.DesignSystem;
using Edvaniq.Client.UI;
using Edvaniq.Client.UI.Feedback;
using Edvaniq.Client.UI.Pages;
using Edvaniq.Client.UI.Shell;

using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Client.UnitTests;

// #552: the short test after the self assessment.
public sealed class PlacementTestTests : BunitContext
{
    private static readonly Guid Goal = Guid.NewGuid();
    private static readonly PlacementQuestion First = Question("Was macht der Zellkern?");
    private static readonly PlacementQuestion Second = Question("Was ist DNA?");
    private static readonly PlacementQuestion Third = Question("Was gehört zur Zelle?", QuestionTypes.MultipleChoice);

    private readonly FakePlacementQuiz placement = new();
    private readonly FakeQuiz quiz = new();
    private readonly FakeLearningMaterial material = new();
    private readonly Drafts drafts = new();

    public PlacementTestTests()
    {
        drafts.Claim("ben");
        Services.AddSingleton<IPlacementQuiz>(placement);
        Services.AddSingleton<IQuiz>(quiz);
        Services.AddSingleton<ILearningMaterial>(material);
        Services.AddSingleton(drafts);
        Services.AddSingleton(RetryTiming.Default with { OfferWait = TimeSpan.FromMilliseconds(200) });
        AddAuthorization().SetAuthorized("ben");
        JSInterop.Mode = JSRuntimeMode.Loose;
        SetRendererInfo(new RendererInfo("WebAssembly", isInteractive: true));
    }

    private BunitNavigationManager Navigation => Services.GetRequiredService<BunitNavigationManager>();

    // AC1: without a test it goes on silently and Back never ends here again.
    [Theory]
    [InlineData("", "")]
    [InlineData("?von=verzeichnis", "themen/verzeichnis?lernziel=")]
    public void Unavailable_GoesOn_AndReplacesItsEntry(string query, string target)
    {
        placement.Found.Enqueue(Quiz(PlacementStatus.Unavailable));

        var page = Render(query);

        Assert.StartsWith(Navigation.BaseUri + target, Navigation.Uri, StringComparison.Ordinal);
        Assert.DoesNotContain("kurztest", Navigation.Uri, StringComparison.Ordinal);
        Assert.True(Navigation.History.First().Options.ReplaceHistoryEntry);
        Assert.Empty(page.FindAll(".notice, .connection-problem"));
    }

    // #558: whoever came from the start page of the goal goes on there
    [Fact]
    public void FromTheStartPage_GoesBackThere()
    {
        placement.Found.Enqueue(Quiz(PlacementStatus.Unavailable));

        Render("?von=start");

        Assert.Equal(Navigation.BaseUri + GoalStartPage.PathOf(Goal, placementSeen: true), Navigation.Uri);
    }

    [Fact]
    public void TheOffer_StartsNothingByItself()
    {
        placement.Found.Enqueue(Quiz(PlacementStatus.Available));

        var page = Render();

        Assert.Equal(["find"], placement.Calls);
        Assert.Equal(FeedbackTexts.Placement.Start, page.Find(".state-actions button").TextContent);
        Assert.Equal((FeedbackTexts.SelfAssessment.Skip, "./"), Link(page.Find(".state-actions a")));
        Assert.Contains(FeedbackTexts.Placement.Rules, page.Markup, StringComparison.Ordinal);
        Assert.Equal(FeedbackTexts.Placement.RateFirst, page.Find(".placement-rate-first").TextContent);
    }

    [Fact]
    public void TheDrawing_NeverTellsRightFromWrong()
    {
        placement.Finishes.Enqueue(Finished(First with { Answered = true, Result = new(false, [1], [0], "Ja.") }));
        var page = Begin(First);
        Assert.Equal(new ThreadShape(ThreadKind.Question), Drawing(page));

        Choose(page, 1);
        Assert.Equal(new ThreadShape(ThreadKind.Question) { Picked = true }, Drawing(page));

        Save(page);
        Assert.Equal(FeedbackTexts.Placement.Done, page.Find("h2").TextContent);
        Assert.Equal(ThreadKind.Path, Drawing(page)?.Kind);
    }

    // AC2: two different choices, page and calls must not differ.
    [Fact]
    public void AfterAnAnswer_NothingDependsOnIt()
    {
        Assert.Equal(After(option: 0), After(option: 1));

        (string Markup, string Calls) After(int option)
        {
            using var context = new PlacementTestTests();
            var page = context.Begin(First, Second);
            Choose(page, option);
            Save(page);
            page.WaitForAssertion(() => Assert.Equal("Frage 2 von 2", Progress(page)));
            return (System.Text.RegularExpressions.Regex.Replace(page.Markup, "report-[0-9a-f]{32}|blazor:[a-zA-Z:]+=\"[^\"]*\"", ""), string.Join(' ', context.placement.Calls));
        }
    }

    [Fact]
    public void EachAnswer_LeadsToTheNextQuestion_AndTheFocusFollows()
    {
        var page = Begin(First, Second, Third);
        Assert.Equal("Frage 1 von 3", Progress(page));
        Assert.Equal("status", page.Find(".placement-progress").GetAttribute("role"));
        AssertFocused(page);

        Choose(page, 1);
        Save(page);

        Assert.Equal("Frage 2 von 3", Progress(page));
        Assert.Contains(Second.Text.RawMarkdown, page.Find("legend").TextContent, StringComparison.Ordinal);
        Assert.Empty(page.FindAll("input[checked]"));
        AssertFocused(page);
        Assert.Equal((First.Id, 1), (placement.Sent.Single().Question, placement.Sent.Single().Chosen.Single()));
        Assert.Equal(["find", "start", "answer"], placement.Calls);
    }

    [Fact]
    public void WithoutAChoice_NothingIsSent()
    {
        var page = Begin(First);

        Save(page);

        Assert.Empty(placement.Sent);
        Assert.Contains(FeedbackTexts.Quiz.NothingChosen, page.Find("[role=alert]").TextContent, StringComparison.Ordinal);

        // #571: a new element is read out again
        var hint = page.FindComponent<Notice>().Instance;
        Save(page);
        Assert.NotSame(hint, page.FindComponent<Notice>().Instance);
    }

    [Fact]
    public void SeveralAnswers_AreSentTogether()
    {
        var page = Begin(Third);
        placement.Finishes.Enqueue(Finished());
        page.Find("#option-0").Change(true);
        page.Find("#option-1").Change(true);
        page.Find("#option-2").Change(true);
        page.Find("#option-1").Change(false);

        Save(page);

        Assert.Equal([0, 2], placement.Sent.Single().Chosen);
    }

    // AC3, and only now right or wrong, closed at first.
    [Fact]
    public void AfterTheLastAnswer_TheEndIsNeutral()
    {
        var page = Begin(First);
        placement.Finishes.Enqueue(Finished(
            First with { Answered = true, Result = new(false, [1], [0], "Er steuert die Zelle.") },
            Second with { Result = new(null, [], [0], "Sie trägt das Erbgut.") }));

        Choose(page, 1);
        Save(page);

        Assert.Equal(["find", "start", "answer", "finish"], placement.Calls);
        Assert.Equal(FeedbackTexts.Placement.Done, page.Find("h2.placement-done").TextContent);
        Assert.Contains(FeedbackTexts.Placement.DoneHint, page.Markup, StringComparison.Ordinal);
        var results = page.Find("details.placement-results");
        Assert.False(results.HasAttribute("open"));
        Assert.Equal(
            [FeedbackTexts.Placement.NotRight, FeedbackTexts.Placement.NotAnswered],
            page.FindAll(".placement-mark").Select(mark => mark.LastChild!.TextContent.Trim()));
        Assert.Contains("Er steuert die Zelle.", results.TextContent, StringComparison.Ordinal);
        Assert.Equal((FeedbackTexts.SelfAssessment.Next, "./"), Link(page.Find(".state-actions a")));
    }

    // #569: the button that had the focus stays until the end is there
    [Fact]
    public async Task FinishingAgain_KeepsTheButton_UntilTheEndIsThere()
    {
        var page = Begin(First);
        placement.Finishes.Enqueue(CallOutcome<PlacementQuiz>.Failed());
        placement.Finishes.Enqueue(CallOutcome<PlacementQuiz>.Failed());
        placement.Finishes.Enqueue(Finished(First with { Answered = true, Result = new(true, [0], [0], "Ja.") }));
        Choose(page, 0);
        Save(page);
        Assert.Contains(FeedbackTexts.Placement.FinishFailed, Status(), StringComparison.Ordinal);

        await FinishAgainAsync();
        Assert.Contains(FeedbackTexts.Placement.FinishFailed, Status(), StringComparison.Ordinal);
        await FinishAgainAsync();

        Assert.Equal(FeedbackTexts.Placement.Done, page.Find("h2.placement-done").TextContent);
        Assert.Equal(3, placement.Calls.Count(call => call == "finish"));

        string Status() => page.Find(".placement-status").TextContent;

        // The region empties in between, or a second failure would stay silent
        async Task FinishAgainAsync()
        {
            placement.FinishGate = new TaskCompletionSource();
            var again = page.Find(".state-actions button").ClickAsync();
            page.WaitForAssertion(() => Assert.Equal(FeedbackTexts.Connection.Retrying, page.Find(".state-actions button").TextContent));
            Assert.DoesNotContain(FeedbackTexts.Placement.FinishFailed, Status(), StringComparison.Ordinal);
            await page.Find(".state-actions button").ClickAsync();
            placement.FinishGate.SetResult();
            await again;
        }
    }

    [Fact]
    public void LeftOutQuestions_ComeBackAtTheEnd()
    {
        var page = Begin(First, Second);
        placement.Finishes.Enqueue(Finished(First, Second));
        page.Find(".placement-leave-out").Click();
        Choose(page, 0);
        Save(page);

        Assert.Equal("Du hast 1 Frage ausgelassen.", page.Find("h2").TextContent);
        Assert.NotNull(page.Find(".placement-finish"));
        page.Find(".placement-back").Click();
        Assert.Equal("Frage 1 von 2", Progress(page));

        page.Find(".placement-leave-out").Click();
        page.Find(".placement-finish").Click();
        Assert.Equal("finish", placement.Calls[^1]);
        Assert.NotNull(page.Find(".placement-done"));
    }

    [Fact]
    public void WithoutAnyAnswer_ThereIsNothingToFinish()
    {
        var page = Begin(First, Second);
        page.Find(".placement-leave-out").Click();
        page.Find(".placement-leave-out").Click();

        Assert.Equal("Du hast 2 Fragen ausgelassen.", page.Find("h2").TextContent);
        Assert.Empty(page.FindAll(".placement-finish"));
        Assert.Equal((FeedbackTexts.Placement.Later, "./"), Link(page.Find(".placement-later")));
    }

    [Fact]
    public void ComingBack_GoesOnWithTheFirstOpenQuestion()
    {
        placement.Found.Enqueue(Quiz(PlacementStatus.Started, First with { Answered = true }, Second));

        var page = Render();
        Assert.Equal(FeedbackTexts.Placement.GoOn, page.Find(".state-actions button").TextContent);
        Assert.Empty(page.FindAll(".placement-rate-first"));
        page.Find(".state-actions button").Click();

        Assert.Equal("Frage 2 von 2", Progress(page));
        Assert.Equal(["find"], placement.Calls);
    }

    [Fact]
    public void TextFromTheAI_IsMarked_InTheTestAndInTheAnswers()
    {
        placement.Finishes.Enqueue(Finished(First with { Answered = true, Result = new(false, [1], [0], "Darum.") }));
        var page = Begin(First);
        Assert.Equal([First.Text.RawMarkdown, "eins", "zwei", "drei"], Marked());

        Choose(page, 1);
        Save(page);

        Assert.Equal([First.Text.RawMarkdown, "zwei", "eins", "Darum."], Marked());
        Assert.Single(page.FindAll(".placement-results .ai-label"));

        IEnumerable<string> Marked() => page.FindAll("[data-ai-generated=true]").Select(element => element.TextContent.Trim());
    }

    // Finished long ago, its questions are gone.
    [Fact]
    public void ATestTakenBefore_SaysSo()
    {
        placement.Found.Enqueue(Finished());

        Assert.Equal(FeedbackTexts.Placement.DoneBefore, Render().Find(".placement-done").TextContent);
    }

    [Fact]
    public void NotAvailableOnTheStart_IsSaid()
    {
        placement.Found.Enqueue(Quiz(PlacementStatus.Available));
        placement.Starts.Enqueue(new(CallResult.NotReady));
        var page = Render();

        page.Find(".state-actions button").Click();

        Assert.Contains(FeedbackTexts.Placement.NotAvailable, page.Find(".placement-status").TextContent, StringComparison.Ordinal);
        Assert.Equal("./", page.Find(".state-actions a").GetAttribute("href"));
    }

    // #571: a new element is read out again
    [Fact]
    public void AStartThatFailsAgain_IsSaidAgain()
    {
        placement.Found.Enqueue(Quiz(PlacementStatus.Available));
        placement.Starts.Enqueue(CallOutcome<PlacementQuiz>.Failed());
        var page = Render();
        page.Find(".state-actions button").Click();
        var hint = page.FindComponent<ConnectionProblem>().Instance;

        page.Find(".state-actions button").Click();

        Assert.NotSame(hint, page.FindComponent<ConnectionProblem>().Instance);
    }

    [Fact]
    public void AnAnswerThatDidntArrive_IsSentAgainAsItWas()
    {
        var page = Begin(First, Second);
        placement.Answers.Enqueue(CallOutcome<bool>.Failed());
        Choose(page, 1);

        Save(page);
        Assert.Contains(FeedbackTexts.Quiz.NotThrough, page.Find("[role=alert]").TextContent, StringComparison.Ordinal);
        Assert.Equal("Frage 1 von 2", Progress(page));

        Save(page);
        Assert.Equal(placement.Sent[0].Ms, placement.Sent[1].Ms);
        Assert.Equal(placement.Sent[0].Chosen, placement.Sent[1].Chosen);
        Assert.Equal("Frage 2 von 2", Progress(page));
    }

    [Fact]
    public void AQuestionThatIsGone_MakesWayForTheNext()
    {
        var page = Begin(First, Second);
        placement.Answers.Enqueue(new(CallResult.NotFound));
        placement.Found.Clear();
        placement.Found.Enqueue(Quiz(PlacementStatus.Started, Second));
        Choose(page, 1);

        Save(page);

        Assert.Equal("Frage 1 von 1", Progress(page));
        Assert.Contains(FeedbackTexts.Placement.QuestionGone, page.Find(".placement-status").TextContent, StringComparison.Ordinal);
    }

    // Gone by the answer, there by the list: never ask in a circle.
    [Fact]
    public void AQuestionStillThere_StaysWithTheProblem()
    {
        var page = Begin(First, Second);
        placement.Answers.Enqueue(new(CallResult.NotFound));
        placement.Found.Clear();
        placement.Found.Enqueue(Quiz(PlacementStatus.Started, First, Second));
        Choose(page, 1);

        Save(page);

        Assert.Equal("Frage 1 von 2", Progress(page));
        Assert.Contains(FeedbackTexts.Quiz.NotThrough, page.Find("[role=alert]").TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public void AllQuestionsGone_LeadsOn()
    {
        var page = Begin(First);
        placement.Answers.Enqueue(new(CallResult.NotFound));
        placement.Found.Clear();
        placement.Found.Enqueue(Quiz(PlacementStatus.Unavailable));
        Choose(page, 1);

        Save(page);

        Assert.Contains(FeedbackTexts.Placement.NotAvailableHint, page.Find(".placement-status").TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public void FinishedInAnotherTab_ShowsTheEnd()
    {
        var page = Begin(First, Second);
        placement.Answers.Enqueue(new(CallResult.NotReady));
        placement.Found.Clear();
        placement.Found.Enqueue(Finished(First with { Answered = true, Result = new(true, [0], [0], "Ja.") }));
        Choose(page, 1);

        Save(page);

        Assert.Equal(FeedbackTexts.Placement.Done, page.Find("h2").TextContent);
        Assert.Empty(page.FindAll(".leave-question"));
    }

    [Fact]
    public void AFinishThatFails_CanBeRepeated()
    {
        var page = Begin(First);
        placement.Finishes.Enqueue(CallOutcome<PlacementQuiz>.Failed());
        placement.Finishes.Enqueue(Finished(First with { Answered = true, Result = new(true, [0], [0], "Ja.") }));
        Choose(page, 0);
        Save(page);
        Assert.Contains(FeedbackTexts.Placement.FinishFailed, page.Find(".placement-status").TextContent, StringComparison.Ordinal);

        page.Find(".state-actions button").Click();

        Assert.Equal(FeedbackTexts.Placement.Done, page.Find("h2").TextContent);
    }

    [Fact]
    public void AReportedQuestion_LeavesTheTest()
    {
        var page = Begin(First, Second);
        page.Find(".report-open").Click();
        page.Find("[data-report=wrong]").Click();

        Assert.Equal("Frage 1 von 1", Progress(page));
        Assert.Contains(Second.Text.RawMarkdown, page.Find("legend").TextContent, StringComparison.Ordinal);
        Assert.Contains(FeedbackTexts.Report.QuestionDone, page.Find(".placement-status").TextContent, StringComparison.Ordinal);
        Assert.Empty(placement.Sent);
    }

    [Fact]
    public void AnUnsavedChoice_IsAskedAbout_ASavedOneIsNot()
    {
        var page = Begin(First, Second);
        Assert.False(page.FindComponent<NavigationLock>().Instance.ConfirmExternalNavigation);
        Choose(page, 1);
        Assert.True(page.FindComponent<NavigationLock>().Instance.ConfirmExternalNavigation);

        Navigation.NavigateTo("./");
        Assert.Contains(FeedbackTexts.Placement.LeaveHint, page.Find(".leave-question").TextContent, StringComparison.Ordinal);
        page.Find(".leave-stay").Click();

        Save(page);
        Navigation.NavigateTo("./");
        Assert.Equal(Navigation.BaseUri, Navigation.Uri);
    }

    // The choice waits for the same account, and nothing is sent by itself.
    [Theory]
    [InlineData("ben", true)]
    [InlineData("anna", false)]
    public async Task AfterANewLogin_TheChoiceIsBack(string account, bool back)
    {
        var page = Begin(First, Second);
        page.Find(".placement-leave-out").Click();
        placement.Answers.Enqueue(CallOutcome<bool>.SignedOut);
        Choose(page, 1);
        Save(page);
        Assert.Contains(FeedbackTexts.Session.AnswerKept, page.Find("[role=alert]").TextContent, StringComparison.Ordinal);
        await DisposeComponentsAsync();
        placement.Found.Clear();
        placement.Found.Enqueue(Quiz(PlacementStatus.Started, First, Second));
        drafts.Claim(account);

        page = Render();

        Assert.Single(placement.Sent);
        Assert.Equal(back, page.FindAll("#option-1[checked]").Count == 1);
        Assert.Equal(back ? "Frage 2 von 2" : null, page.FindAll(".placement-progress").SingleOrDefault()?.TextContent);
    }

    [Theory]
    [InlineData(DocumentOrigins.Synthetic, true)]
    [InlineData("material", false)]
    public void TheLabel_SaysWhenThereIsNoMaterial(string origin, bool without)
    {
        material.Documents(new DocumentInfo(First.DocumentId!.Value, "Zelle", DocumentStatus.Ready, DateTimeOffset.UnixEpoch, Origin: origin));

        var page = Begin(First);

        page.WaitForAssertion(() => Assert.Equal(
            without ? FeedbackTexts.Sources.AiWithoutMaterial : FeedbackTexts.Sources.AiGenerated, page.Find(".ai-label").TextContent));
    }

    [Theory]
    [InlineData(PlacementStatus.Unavailable, false)]
    [InlineData(PlacementStatus.Available, true)]
    [InlineData(PlacementStatus.Started, true)]
    [InlineData(PlacementStatus.Finished, false)]
    public void TheLink_IsOnlyThereWhileTheTestCanBeTaken(PlacementStatus status, bool there)
    {
        placement.Found.Enqueue(Quiz(status));

        var link = Render<PlacementLink>(parameters => parameters.Add(link => link.GoalId, Goal).Add(link => link.FromDirectory, true));

        Assert.Equal(there ? [(FeedbackTexts.Placement.Take, PlacementTest.PathOf(Goal, true))] : [], link.FindAll("a").Select(Link));
    }

    [Fact]
    public void TheLink_AsksAgainWhenThePageChanges_AndKeepsQuietAboutFailures()
    {
        placement.Found.Enqueue(CallOutcome<PlacementQuiz>.Failed());
        placement.Found.Enqueue(Quiz(PlacementStatus.Available));
        var link = Render<PlacementLink>(parameters => parameters.Add(link => link.GoalId, Goal).Add(link => link.State, 1));
        Assert.Empty(link.FindAll("a"));
        Assert.Equal("true", Assert.Single(link.FindAll("*")).GetAttribute("aria-hidden"));

        link.Render(parameters => parameters.Add(link => link.State, 1));
        Assert.Single(placement.Calls);
        link.Render(parameters => parameters.Add(link => link.State, 2));
        Assert.Single(link.FindAll("a"));
    }

    // Nothing may move under the user's finger.
    [Fact]
    public async Task TheLink_StaysAway_WhenTheAnswerComesTooLate()
    {
        placement.FindGate = new TaskCompletionSource();
        placement.Found.Enqueue(Quiz(PlacementStatus.Available));
        var link = Render<PlacementLink>(parameters => parameters.Add(link => link.GoalId, Goal));
        await Task.Delay(600, Xunit.TestContext.Current.CancellationToken);

        placement.FindGate.SetResult();
        await Task.Delay(100, Xunit.TestContext.Current.CancellationToken);

        Assert.Equal(["find"], placement.Calls);
        Assert.Empty(link.FindAll("a"));
    }

    private static PlacementQuestion Question(string text, string type = QuestionTypes.SingleChoice) =>
        new(Guid.NewGuid(), Guid.NewGuid(), type, text, ["eins", "zwei", "drei"], false, Guid.NewGuid());

    private static CallOutcome<PlacementQuiz> Quiz(PlacementStatus status, params PlacementQuestion[] questions) =>
        CallOutcome<PlacementQuiz>.Ok(new(status, questions));

    private static CallOutcome<PlacementQuiz> Finished(params PlacementQuestion[] questions) => Quiz(PlacementStatus.Finished, questions);

    private IRenderedComponent<PlacementTest> Begin(params PlacementQuestion[] questions)
    {
        placement.Found.Enqueue(Quiz(PlacementStatus.Available));
        placement.Starts.Enqueue(Quiz(PlacementStatus.Started, questions));
        var page = Render();
        page.Find(".state-actions button").Click();
        return page;
    }

    private IRenderedComponent<PlacementTest> Render(string query = "")
    {
        Navigation.NavigateTo(PlacementTest.PathOf(Goal) + query);
        return Render<PlacementTest>(parameters => parameters.Add(page => page.Id, Goal));
    }

    private static void Choose(IRenderedComponent<PlacementTest> page, int option) => page.Find($"#option-{option}").Change(true);

    private static void Save(IRenderedComponent<PlacementTest> page) => page.Find(".placement-form").Submit();

    private static ThreadShape? Drawing(IRenderedComponent<PlacementTest> page) => page.FindComponents<ThreadScene>()[^1].Instance.Shape;

    private static string Progress(IRenderedComponent<PlacementTest> page) => page.Find(".placement-progress").TextContent;

    private static (string Text, string? Href) Link(IElement link) => (link.TextContent, link.GetAttribute("href"));

    private void AssertFocused(IRenderedComponent<PlacementTest> page)
    {
        var id = page.Find("legend").Attributes.Single(attribute => attribute.Name.Equals("blazor:elementReference", StringComparison.OrdinalIgnoreCase)).Value;
        page.WaitForAssertion(() => Assert.Equal(
            id, ((ElementReference)JSInterop.Invocations["Blazor._internal.domWrapper.focus"].Last().Arguments[0]!).Id));
    }
}