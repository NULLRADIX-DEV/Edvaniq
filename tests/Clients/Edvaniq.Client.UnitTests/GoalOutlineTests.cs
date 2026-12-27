using AngleSharp.Dom;

using Bunit;
using Bunit.TestDoubles;

using Edvaniq.Client.Core;
using Edvaniq.Client.UI.Feedback;
using Edvaniq.Client.UI.Pages;
using Edvaniq.Client.UI.Shell;

using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Client.UnitTests;

// #562: from the subject to the topics taken, and nothing is sent before the user takes them.
public sealed class GoalOutlineTests : BunitContext
{
    private static readonly LearningGoalInfo Bio = new(
        Guid.NewGuid(), LearningGoalValues.FreeLearning, "Biologie", null, null, null, "de", "das Abitur schaffen", DateTime.UnixEpoch);

    private static readonly TopicOutline Proposal = new(
        Guid.NewGuid(), Bio.Id, "Biologie", "das Abitur schaffen", 6, OutlineStatus.Ready,
        [new("Zelle", ["Kern", "Membran"]), new("Genetik", [])]);

    private static readonly TopicOutline Pending = Proposal with { Status = OutlineStatus.Pending, Topics = [] };

    private static readonly TopicOutline Direct = WithLessons(LessonStatus.Waiting, LessonStatus.Waiting) with
    {
        Subject = "Java",
        Goal = null,
        Weeks = OutlineValues.DirectWeeks,
        Direct = true,
        Confirmed = true,
    };

    private static readonly TopicOutline Unclear = Direct with
    {
        Status = OutlineStatus.Unclear,
        Topics = [],
        Confirmed = false,
        Areas = ["Java (Programmiersprache)", "Java (Insel)"],
    };

    private readonly FakeLearningGoals goals = new();
    private readonly FakeTopicOutlines outlines = new();
    private readonly FakeLearningMaterial material = new();
    private readonly FakeReturnSignal comeback = new();
    private readonly Drafts drafts = new();
    private readonly SessionWatch watch = new();

    // Only the tests that ask for it have one
    private FakeTodayPlan? plan;

    public GoalOutlineTests()
    {
        goals.Loads.Enqueue(CallOutcome<LearningGoalInfo>.Ok(Bio));
        drafts.Claim("ben");
        Services.AddSingleton<ILearningGoals>(goals);
        Services.AddSingleton<ITopicOutlines>(outlines);
        Services.AddSingleton<ILearningMaterial>(material);
        Services.AddTransient<ITodayPlan>(_ => plan!);
        Services.AddSingleton<IReturnSignal>(comeback);
        Services.AddSingleton(drafts);
        Services.AddSingleton(watch);
        Services.AddSingleton(new SummaryPolling(TimeSpan.FromMilliseconds(10), TimeSpan.FromMilliseconds(60)));
        AddAuthorization().SetAuthorized("ben");
        JSInterop.Mode = JSRuntimeMode.Loose;
        SetRendererInfo(new RendererInfo("WebAssembly", isInteractive: true));
    }

    private BunitNavigationManager Navigation => Services.GetRequiredService<BunitNavigationManager>();

    [Fact]
    public void WithoutAnOutline_TheFormStartsFromTheGoal()
    {
        var page = Open();

        Assert.Equal(("Biologie", "das Abitur schaffen", ""), (Value(page, "#outline-subject"), Value(page, "#outline-goal"), Value(page, "#outline-weeks")));
        Assert.Contains("outline-note", page.Find("#outline-goal").GetAttribute("aria-describedby")!.Split(' '));
        Assert.Equal(FeedbackTexts.PersonalData.Note, page.Find("#outline-note").TextContent);
        Assert.Empty(page.FindAll(".outline-back, .outline-replaces"));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("53")]
    [InlineData("2,5")]
    [InlineData("-3")]
    [InlineData("bald")]
    [InlineData("")]
    public void WeeksThatDontWork_AreSaidAtTheField(string weeks)
    {
        var page = Open();

        Ask(page, weeks);

        Assert.Empty(outlines.Requested);
        Assert.Contains(FeedbackTexts.Outline.WeeksInvalid, page.Find("#outline-weeks-error").TextContent);
    }

    [Fact]
    public void SubjectAndGoal_AreCheckedToo()
    {
        var page = Open();
        page.Find("#outline-subject").Input(" ");
        page.Find("#outline-goal").Input(new string('a', OutlineValues.GoalMaxLength + 1));

        Ask(page, "4");

        Assert.Empty(outlines.Requested);
        Assert.Contains(FeedbackTexts.Outline.SubjectMissing, page.Find("#outline-subject-error").TextContent);
        Assert.Contains(FeedbackTexts.Outline.TooLong, page.Find("#outline-goal-error").TextContent);
    }

    [Fact]
    public void Asking_WaitsForTheProposal()
    {
        var page = Open();
        outlines.Requests.Enqueue(Ok(Pending));
        outlines.Latest.Enqueue(Ok(Pending));
        outlines.Latest.Enqueue(Ok(Proposal));

        Ask(page, " 6 ");

        Assert.Equal(new OutlineRequest(Bio.Id, "Biologie", "das Abitur schaffen", 6), Assert.Single(outlines.Requested));
        page.WaitForAssertion(() => Assert.Equal(["Zelle", "Kern", "Membran", "Genetik"], Names(page)));
        Assert.Equal(FeedbackTexts.Outline.Ready, page.Find(".outline-status[role=status] h2").TextContent);
        Assert.Equal(2, page.Markup.Split(FeedbackTexts.Outline.Ready).Length);
        Assert.Contains(FeedbackTexts.Sources.AiWithoutMaterial, page.Find(".ai-note").TextContent);
        Assert.Contains(FeedbackTexts.Outline.LessonsFollow, page.Find(".outline-follow").TextContent);
    }

    [Fact]
    public void ALongWait_EndsWithAButton()
    {
        outlines.Latest.Enqueue(Ok(Pending));
        var page = Open();

        page.WaitForAssertion(() => Assert.Contains(FeedbackTexts.Outline.Slow, page.Find(".outline-status").TextContent));
        outlines.Latest.Clear();
        outlines.Latest.Enqueue(Ok(Proposal));
        page.Find(".state-actions button").Click();

        page.WaitForAssertion(() => Assert.Equal(["Zelle", "Kern", "Membran", "Genetik"], Names(page)));
    }

    [Fact]
    public void ALimitWhileWaiting_IsWaitedOut()
    {
        outlines.Latest.Enqueue(Ok(Pending));
        outlines.Latest.Enqueue(new CallOutcome<TopicOutline>(CallResult.Limited, RetryAfter: TimeSpan.FromMilliseconds(5)));
        outlines.Latest.Enqueue(Ok(Proposal));

        var page = Open();

        page.WaitForAssertion(() => Assert.Equal(4, Names(page).Length));
    }

    [Fact]
    public void AnOutlineOfAnotherGoal_IsSaid_AndTheInputStays()
    {
        var page = Open();
        outlines.Requests.Enqueue(Ok(Pending with { LearningGoalId = Guid.NewGuid() }));

        Ask(page, "4");

        Assert.Contains(FeedbackTexts.Outline.OtherGoal, page.Find(".outline-request-status").TextContent);
        Assert.Equal("4", Value(page, "#outline-weeks"));
    }

    [Fact]
    public void WhatContentRefuses_StandsAtTheField()
    {
        var page = Open();
        outlines.Requests.Enqueue(new CallOutcome<TopicOutline>(
            CallResult.Rejected, FieldErrors: new Dictionary<string, string> { [OutlineValues.Fields.Subject] = "Gib ein anderes Fach an." }));

        Ask(page, "4");

        Assert.Contains("Gib ein anderes Fach an.", page.Find("#outline-subject-error").TextContent);
        page.Find("#outline-subject").Input("Chemie");
        Assert.Empty(page.FindAll("#outline-subject-error"));
    }

    [Fact]
    public void ALimitWhileAsking_SaysWhy()
    {
        var page = Open();
        outlines.Requests.Enqueue(new CallOutcome<TopicOutline>(CallResult.Limited, Messages: ["Dein Kontingent ist aufgebraucht."]));

        Ask(page, "4");

        Assert.Contains("Dein Kontingent ist aufgebraucht.", page.Find(".outline-request-status").TextContent);
        Assert.Equal("4", Value(page, "#outline-weeks"));
    }

    // AC4: the same input again, without typing it.
    [Fact]
    public void AFailedOutline_CanBeTriedAgain()
    {
        outlines.Latest.Enqueue(Ok(Pending with { Status = OutlineStatus.Failed, FailureReason = "Die KI war nicht erreichbar." }));
        outlines.Requests.Enqueue(Ok(Proposal));
        var page = Open();
        Assert.Contains("Die KI war nicht erreichbar.", page.Find(".outline-failed").TextContent);

        page.Find(".outline-again").Click();

        Assert.Equal(new OutlineRequest(Bio.Id, "Biologie", "das Abitur schaffen", 6), Assert.Single(outlines.Requested));
        Assert.Equal(4, Names(page).Length);
    }

    [Fact]
    public void AnInappropriateOne_OnlyLeadsBackToTheInput()
    {
        outlines.Latest.Enqueue(Ok(Pending with { Status = OutlineStatus.Failed, Inappropriate = true }));
        var page = Open();
        Assert.Empty(page.FindAll(".outline-again"));

        page.Find(".outline-change-input").Click();

        Assert.Equal("6", Value(page, "#outline-weeks"));
    }

    // #564: the one thing the AI may ask back
    [Fact]
    public void AnUnclearTopic_OffersItsAreas_AndThePickedOneStartsAtOnce()
    {
        outlines.Latest.Enqueue(Ok(Unclear));
        outlines.Requests.Enqueue(Ok(Direct with { Subject = "Java (Insel)", Status = OutlineStatus.Pending, Topics = [], Confirmed = false }));
        goals.Loads.Clear();
        goals.Loads.Enqueue(CallOutcome<LearningGoalInfo>.Ok(Bio with { Name = "Java" }));
        var page = Open();
        Assert.Contains("Was meinst du mit „Java“?", page.Find("h2[data-focus-rescue]").TextContent);
        Assert.Equal(["Java (Programmiersprache)", "Java (Insel)"], page.FindAll(".outline-area").Select(area => area.TextContent));
        outlines.Latest.Clear();
        outlines.Latest.Enqueue(Ok(Direct));

        page.FindAll(".outline-area")[1].Click();

        Assert.Equal(new OutlineRequest(Bio.Id, "Java (Insel)", "Java", OutlineValues.DirectWeeks, Direct: true), Assert.Single(outlines.Requested));
        Assert.Equal("Java (Insel)", Assert.Single(goals.Changed).Goal.Name);
        page.WaitForAssertion(() => Assert.Equal(2, page.FindAll(".lessons-list li").Count));
        Assert.Contains(FeedbackTexts.Sources.AiWithoutMaterial, page.Find(".ai-note").TextContent);
    }

    [Fact]
    public void AGoalTheUserRenamed_KeepsItsName()
    {
        outlines.Latest.Enqueue(Ok(Unclear));
        outlines.Requests.Enqueue(Ok(Direct));

        Open().Find(".outline-area").Click();

        Assert.Single(outlines.Requested);
        Assert.Empty(goals.Changed);
    }

    [Fact]
    public void ALimitWhilePicking_IsSaid_AndTheAreasStay()
    {
        outlines.Latest.Enqueue(Ok(Unclear));
        outlines.Requests.Enqueue(new CallOutcome<TopicOutline>(CallResult.Limited, Messages: ["Dein Kontingent ist aufgebraucht."]));
        var page = Open();

        page.Find(".outline-area").Click();

        Assert.Contains("Dein Kontingent ist aufgebraucht.", page.Find(".outline-request-status").TextContent);
        Assert.Equal(2, page.FindAll(".outline-area").Count);
        Assert.Empty(goals.Changed);
    }

    [Fact]
    public void AFailedDirectOne_StaysDirect()
    {
        outlines.Latest.Enqueue(Ok(Direct with { Status = OutlineStatus.Failed, Topics = [], Confirmed = false }));
        outlines.Requests.Enqueue(Ok(Direct));
        var page = Open();

        page.Find(".outline-again").Click();

        Assert.True(Assert.Single(outlines.Requested).Direct);
        Assert.Equal(2, page.FindAll(".lessons-list li").Count);
    }

    // AC1 and AC3: everything can be changed, and only the last button sends it.
    [Fact]
    public void Editing_SendsNothing_UntilTheTopicsAreTaken()
    {
        var page = OpenProposal();

        Tool(page, "Zelle", ".outline-rename").Click();
        page.Find(".topic-form input").Input("Zellbiologie");
        page.Find(".topic-form").Submit();
        Assert.Contains("Das Thema heißt jetzt „Zellbiologie“.", Said(page));

        Tool(page, "Genetik", ".outline-add-subtopic").Click();
        page.Find(".topic-form input").Input("DNA");
        page.Find(".topic-form").Submit();
        Tool(page, "Membran", ".outline-remove").Click();
        Assert.Contains("„Membran“ ist entfernt.", Said(page));
        Add(page, "Evolution");
        Assert.Contains("„Evolution“ ist hinzugefügt.", Said(page));
        Assert.Equal("", Value(page, "#outline-add-name"));

        Assert.Empty(outlines.Confirmed);
        Assert.Empty(material.Retried);
        outlines.Confirmations.Enqueue(Taken());
        page.Find(".outline-confirm").Click();

        var (id, topics) = Assert.Single(outlines.Confirmed);
        Assert.Equal(Proposal.Id, id);
        Assert.Equal(["Zellbiologie: Kern", "Genetik: DNA", "Evolution"], topics);
        Assert.Contains(FeedbackTexts.Outline.Confirmed, page.Find(".outline-status").TextContent);
        Assert.Equal(FeedbackTexts.Outline.LessonsHeading, page.Find("h2").TextContent);
    }

    // Names Knowledge would call the same must not hold up what the AI proposed.
    [Fact]
    public void AnUntouchedProposal_CanAlwaysBeTaken()
    {
        var page = OpenProposal(Proposal with { Topics = [new("C#", []), new("C++", []), new("C", ["c"])] });
        outlines.Confirmations.Enqueue(Taken());

        page.Find(".outline-confirm").Click();

        Assert.Equal(["C#", "C++", "C: c"], Assert.Single(outlines.Confirmed).Topics);
        Assert.Contains(FeedbackTexts.Outline.Confirmed, page.Find(".outline-status").TextContent);
    }

    [Fact]
    public void Remove_CanBeUndone_WithTheSubtopics()
    {
        var page = OpenProposal();

        Tool(page, "Zelle", ".outline-remove").Click();
        Assert.Contains("„Zelle“ ist samt 2 Unterthemen entfernt.", Said(page));
        Assert.Equal(["Genetik"], Names(page));
        page.Find(".outline-undo").Click();

        Assert.Contains("„Zelle“ ist wieder da.", Said(page));
        Assert.Equal(["Zelle", "Kern", "Membran", "Genetik"], Names(page));
        Assert.Empty(page.FindAll(".outline-undo"));
    }

    // bUnit only knows the reference of a freshly rendered element, look it up before it changes.
    [Fact]
    public void TheFocus_FollowsTheNextStep()
    {
        var page = OpenProposal();
        var genetics = ReferenceId(Entry(page, "Genetik").QuerySelector(".outline-name")!);
        var addField = ReferenceId(page.Find("#outline-add-name"));

        Tool(page, "Zelle", ".outline-remove").Click();
        AssertFocused(ReferenceId(page.Find(".outline-undo")));

        Add(page, "Evolution");
        AssertFocused(addField);

        Tool(page, "Genetik", ".outline-add-subtopic").Click();
        AssertFocused(ReferenceId(page.Find(".topic-form input")));

        page.Find(".topic-form").KeyDown("Escape");
        AssertFocused(ReferenceId(Tool(page, "Genetik", ".outline-add-subtopic")));

        outlines.Confirmations.Enqueue(new CallOutcome<OutlineConfirmation>(
            CallResult.Rejected, new OutlineConfirmation(NameErrors: [new(1, null, "Zu lang."), new(0, null, "Doppelt.")])));
        page.Find(".outline-confirm").Click();
        AssertFocused(genetics);
    }

    [Fact]
    public void WithoutTopics_ThereIsNothingToTake()
    {
        var page = OpenProposal(Proposal with { Topics = [new("Zelle", [])] });

        Tool(page, "Zelle", ".outline-remove").Click();

        Assert.Contains(FeedbackTexts.Outline.Empty, page.Find(".outline-edit-status").TextContent);
        Assert.Empty(page.FindAll(".outline-confirm"));
        Assert.NotNull(page.Find(".outline-undo"));
    }

    // AC2: the button stays, it says why nothing more fits.
    [Fact]
    public void MoreThanTheLimit_IsRefusedWithAHint()
    {
        var full = Enumerable.Range(1, OutlineValues.MaxTopics)
            .Select(number => new OutlineTopic($"Thema {number}", number == 1 ? [.. Enumerable.Range(1, OutlineValues.MaxSubtopics).Select(part => $"Teil {part}")] : []));
        var page = OpenProposal(Proposal with { Topics = [.. full] });
        var before = Names(page);

        Add(page, "Eins zu viel");
        Assert.Contains(FeedbackTexts.Outline.TopicsFull, Said(page));
        Assert.Equal("Eins zu viel", Value(page, "#outline-add-name"));

        Tool(page, "Thema 1", ".outline-add-subtopic").Click();
        Assert.Contains(FeedbackTexts.Outline.SubtopicsFull, Said(page));
        Assert.Empty(page.FindAll(".topic-form"));
        Assert.Equal(before, Names(page));

        Tool(page, "Thema 2", ".outline-remove").Click();
        page.Find(".outline-add-form").Submit();
        Assert.Contains("Eins zu viel", Names(page));
    }

    [Theory]
    [InlineData("kern", FeedbackTexts.Outline.NameTaken)]
    [InlineData(" ", FeedbackTexts.TopicEditing.NameEmpty)]
    public void ANameThatDoesntWork_IsSaidAtTheField(string name, string expected)
    {
        var page = OpenProposal();

        Add(page, name);
        Assert.Contains(expected, page.Find("#outline-add-name-error").TextContent);

        Tool(page, "Genetik", ".outline-rename").Click();
        page.Find(".topic-form input").Input(name);
        page.Find(".topic-form").Submit();
        Assert.Contains(expected, page.Find(".topic-form .field-error").TextContent);
        Assert.Contains("Genetik", Names(page));
    }

    [Fact]
    public void Escape_ClosesTheForm()
    {
        var page = OpenProposal();
        Tool(page, "Genetik", ".outline-rename").Click();
        page.Find(".topic-form input").Input("Gene");

        page.Find(".topic-form").KeyDown("Escape");

        Assert.Empty(page.FindAll(".topic-form"));
        Assert.Contains("Genetik", Names(page));
    }

    [Fact]
    public void ANameNotTakenYet_HoldsUpTheConfirmation()
    {
        var page = OpenProposal();
        Tool(page, "Genetik", ".outline-rename").Click();
        page.Find(".topic-form input").Input("Gene");

        page.Find(".outline-confirm").Click();
        Assert.Contains(FeedbackTexts.Outline.OpenName, page.Find(".outline-confirm-status").TextContent);

        page.Find(".topic-form").Submit();
        page.Find("#outline-add-name").Input("Evolution");
        page.Find(".outline-confirm").Click();
        Assert.Contains(FeedbackTexts.Outline.OpenTopic, page.Find(".outline-confirm-status").TextContent);
        Assert.Empty(outlines.Confirmed);
    }

    [Fact]
    public void NamesContentRefuses_StandAtTheirTopic_UntilRenamed()
    {
        var page = OpenProposal();
        outlines.Confirmations.Enqueue(new CallOutcome<OutlineConfirmation>(
            CallResult.Rejected, new OutlineConfirmation(NameErrors: [new(0, 1, "Diesen Namen gibt es schon.")])));

        page.Find(".outline-confirm").Click();

        var entry = Entry(page, "Membran");
        Assert.Contains("Diesen Namen gibt es schon.", entry.QuerySelector(".input-error")!.TextContent);
        Assert.Equal(entry.QuerySelector(".input-error")!.Id, entry.QuerySelector(".outline-name")!.GetAttribute("aria-describedby"));

        Tool(page, "Membran", ".outline-rename").Click();
        page.Find(".topic-form input").Input("Zellmembran");
        page.Find(".topic-form").Submit();
        Assert.Empty(page.FindAll(".input-error"));
    }

    [Theory]
    [InlineData(CallResult.Rejected, OutlineRefusal.TooManyTopics, FeedbackTexts.Outline.TopicsFull)]
    [InlineData(CallResult.Rejected, OutlineRefusal.TooManySubtopics, FeedbackTexts.Outline.SubtopicsFull)]
    [InlineData(CallResult.Conflict, OutlineRefusal.GoalHasLessons, FeedbackTexts.Outline.GoalHasLessons)]
    [InlineData(CallResult.Failed, OutlineRefusal.Other, FeedbackTexts.Outline.ConfirmFailedHint)]
    [InlineData(CallResult.SignedOut, OutlineRefusal.Other, FeedbackTexts.Outline.SignedOut)]
    public void ARefusedConfirmation_SaysWhy_AndKeepsTheTopics(CallResult result, OutlineRefusal refusal, string expected)
    {
        var page = OpenProposal();
        Add(page, "Evolution");
        outlines.Confirmations.Enqueue(new CallOutcome<OutlineConfirmation>(result, new OutlineConfirmation(Refusal: refusal)));

        page.Find(".outline-confirm").Click();

        Assert.Contains(expected, page.Find(".outline-confirm-status").TextContent);
        Assert.Contains("Evolution", Names(page));
    }

    [Fact]
    public void ALimitWhileConfirming_SaysWhy()
    {
        var page = OpenProposal();
        outlines.Confirmations.Enqueue(new CallOutcome<OutlineConfirmation>(CallResult.Limited, Messages: ["Die KI ist pausiert."]));

        page.Find(".outline-confirm").Click();

        Assert.Contains("Die KI ist pausiert.", page.Find(".outline-confirm-status").TextContent);
    }

    // Taken in another tab: the page shows how far the texts are.
    [Fact]
    public void AlreadyTaken_ShowsTheLessons()
    {
        var page = OpenProposal();
        outlines.Confirmations.Enqueue(new CallOutcome<OutlineConfirmation>(
            CallResult.Conflict, new OutlineConfirmation(Refusal: OutlineRefusal.AlreadyConfirmed)));
        outlines.Latest.Clear();
        outlines.Latest.Enqueue(Ok(WithLessons(LessonStatus.Ready, LessonStatus.Ready)));

        page.Find(".outline-confirm").Click();

        Assert.Contains(FeedbackTexts.Outline.AlreadyConfirmed, page.Find(".outline-status").TextContent);
        Assert.Contains(FeedbackTexts.Outline.AllLessonsDone, page.Find(".lessons-status").TextContent);
    }

    // What is on its way stays as it is, a second press sends nothing.
    [Fact]
    public void WhileConfirming_NothingChanges()
    {
        var page = OpenProposal();
        outlines.HoldConfirm = new TaskCompletionSource();
        outlines.Confirmations.Enqueue(Taken());
        page.Find(".outline-confirm").Click();
        Assert.Equal(FeedbackTexts.Outline.Confirming, page.Find(".outline-confirm").TextContent);

        page.Find(".outline-confirm").Click();
        Tool(page, "Genetik", ".outline-remove").Click();
        Assert.Contains("Genetik", Names(page));
        Assert.Single(outlines.Confirmed);

        page.InvokeAsync(outlines.HoldConfirm.SetResult);
        page.WaitForAssertion(() => Assert.NotNull(page.Find(".lessons-list")));
    }

    [Fact]
    public void NewInput_KeepsTheChanges_AndWarnsOnlyIfThereAreAny()
    {
        var page = OpenProposal();
        page.Find(".outline-change-input").Click();
        Assert.Empty(page.FindAll(".outline-replaces"));
        page.Find(".outline-back").Click();

        Add(page, "Evolution");
        page.Find(".outline-change-input").Click();
        Assert.Equal(FeedbackTexts.Outline.ReplacesChanges, page.Find(".outline-replaces").TextContent);
        page.Find(".outline-back").Click();

        Assert.Contains("Evolution", Names(page));
    }

    [Fact]
    public void Leaving_AsksOnlyWithChanges()
    {
        var page = OpenProposal();
        Assert.False(page.FindComponent<Microsoft.AspNetCore.Components.Routing.NavigationLock>().Instance.ConfirmExternalNavigation);
        Add(page, "Evolution");
        Assert.True(page.FindComponent<Microsoft.AspNetCore.Components.Routing.NavigationLock>().Instance.ConfirmExternalNavigation);

        Navigation.NavigateTo("themen");
        Assert.Contains(FeedbackTexts.Outline.LeaveHint, page.Find(".leave-question").TextContent);
        page.Find(".leave-stay").Click();
        Assert.Empty(page.FindAll(".leave-question"));
        Assert.Contains("Evolution", Names(page));

        Navigation.NavigateTo("themen");
        page.Find(".leave-discard").Click();
        Assert.EndsWith("/themen", Navigation.Uri, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AfterTheLoginRanOut_TheChangesAreBack()
    {
        var page = OpenProposal();
        Add(page, "Evolution");
        watch.Report();
        Navigation.NavigateTo("login");
        Assert.EndsWith("/login", Navigation.Uri, StringComparison.Ordinal);
        await DisposeComponentsAsync();
        watch.Reset();

        Assert.Equal(["Zelle", "Kern", "Membran", "Genetik", "Evolution"], Names(Open()));
    }

    [Fact]
    public async Task AnotherAccount_NeverSeesTheChanges()
    {
        var page = OpenProposal();
        Add(page, "Geheim");
        watch.Report();
        await DisposeComponentsAsync();
        watch.Reset();

        drafts.Claim("anna");

        Assert.DoesNotContain("Geheim", Names(Open()));
    }

    [Fact]
    public void Lessons_ShowTheStateOfEachTopic()
    {
        outlines.Latest.Enqueue(Ok(WithLessons(LessonStatus.WaitingForQuota, LessonStatus.Ready)));

        var page = Open();

        Assert.Equal(
            [FeedbackTexts.Outline.Lessons[LessonStatus.WaitingForQuota], FeedbackTexts.Outline.Lessons[LessonStatus.Ready]],
            page.FindAll(".lesson-state").Select(state => state.LastChild!.TextContent));
        Assert.Equal("Fertige Lerntexte: 1 von 2", page.Find(".lessons-done").TextContent);
        Assert.Equal($"themen/verzeichnis?lernziel={Bio.Id}", page.Find(".state-actions a").GetAttribute("href"));
        Assert.Equal($"lernziele/{Bio.Id}/einschaetzung?von=verzeichnis", page.Find(".assessment-link").GetAttribute("href"));
        Assert.Empty(page.FindAll(".outline-confirmed"));

        // back in the tab the next day
        outlines.Latest.Clear();
        outlines.Latest.Enqueue(Ok(WithLessons(LessonStatus.Ready, LessonStatus.Ready)));
        comeback.Return();
        page.WaitForAssertion(() => Assert.Equal(FeedbackTexts.Outline.AllLessonsDone, page.Find(".lessons-done").TextContent));
    }

    // #1419: Knowledge knows which topic a text belongs to
    [Fact]
    public void WrittenLesson_LeadsToItsText()
    {
        var outline = WithLessons(LessonStatus.Questions, LessonStatus.WaitingForQuota);
        var cell = Guid.NewGuid();
        material.Topics(
            new TopicInfo(cell, "Zelle", [], outline.Topics[0].Lesson!.DocumentId, LearningGoalId: Bio.Id),
            new TopicInfo(Guid.NewGuid(), "Genetik", [], outline.Topics[1].Lesson!.DocumentId, LearningGoalId: Bio.Id));
        outlines.Latest.Enqueue(Ok(outline));

        var link = Assert.Single(Open().FindAll(".lessons-list .learning-text-link"));

        Assert.Equal(($"themen/{cell}/lerntext", "Lerntext lesen zu „Zelle“"), (link.GetAttribute("href"), link.TextContent));
    }

    [Fact]
    public void WrittenLesson_WithoutItsTopic_HasNoLink()
    {
        material.Topics(CallOutcome<IReadOnlyList<TopicInfo>>.Failed());
        outlines.Latest.Enqueue(Ok(WithLessons(LessonStatus.Ready, LessonStatus.Ready)));

        var page = Open();

        Assert.Equal(2, page.FindAll(".lesson-state").Count);
        Assert.Empty(page.FindAll(".learning-text-link"));
    }

    // #564: the way into the first session, once the plan has something of this goal
    [Fact]
    public void LearnNow_ComesWithTheFirstBlockOfTheGoal()
    {
        var block = Guid.NewGuid();
        plan = new FakeTodayPlan()
            .Answer(PlanOf(new PlanBlock(Guid.NewGuid(), 20, BlockKind.Learn, Id: Guid.NewGuid(), LearningGoalId: Guid.NewGuid())))
            .Answer(PlanOf(
                new PlanBlock(Guid.NewGuid(), 20, BlockKind.Learn, Done: true, Id: Guid.NewGuid(), LearningGoalId: Bio.Id),
                new PlanBlock(Guid.NewGuid(), 20, BlockKind.Learn, Id: block, LearningGoalId: Bio.Id)));
        outlines.Latest.Enqueue(Ok(WithLessons(LessonStatus.Ready, LessonStatus.Failed)));

        var page = Open();

        page.WaitForAssertion(() => Assert.Equal(
            ($"lernen/{block}", FeedbackTexts.Plan.LearnNow),
            (page.Find(".learn-now-button").GetAttribute("href"), page.Find(".learn-now-button").TextContent)));
        Assert.Equal((2, 1), (plan.Calls, outlines.Looks));
    }

    [Fact]
    public void LearnNow_StaysWhileThePageLooksAgain_AndGoesWithTheBlock()
    {
        plan = new FakeTodayPlan().Answer(PlanOf(new PlanBlock(Guid.NewGuid(), 20, BlockKind.Learn, Id: Guid.NewGuid(), LearningGoalId: Bio.Id))).Answer(PlanOf());
        outlines.Latest.Enqueue(Ok(WithLessons(LessonStatus.Ready, LessonStatus.Ready)));
        var page = Open();
        page.WaitForElement(".learn-now-button");

        plan.Gate = new TaskCompletionSource();
        comeback.Return();
        page.WaitForAssertion(() => Assert.Equal(2, plan.Calls));
        Assert.NotNull(page.Find(".learn-now-button"));

        plan.Gate.SetResult();
        page.WaitForAssertion(() => Assert.Empty(page.FindAll(".learn-now-button")));
    }

    [Fact]
    public void LearnNow_StaysAway_WithoutABlockOfTheGoal()
    {
        plan = new FakeTodayPlan().Answer(PlanOf(new PlanBlock(Guid.NewGuid(), 20, BlockKind.Learn, Id: Guid.NewGuid(), LearningGoalId: Guid.NewGuid())));
        outlines.Latest.Enqueue(Ok(WithLessons(LessonStatus.Ready, LessonStatus.Ready)));

        var page = Open();

        var renders = page.RenderCount;
        Assert.True(SpinWait.SpinUntil(() => plan.Calls > 2, TimeSpan.FromSeconds(5)));
        Thread.Sleep(300);
        Assert.InRange(plan.Calls, 3, 10);
        Assert.Equal(renders, page.RenderCount);
        Assert.Empty(page.FindAll(".learn-now-button"));
    }

    [Fact]
    public void CheckAgain_StaysWhileOnlyThePlanIsAsked()
    {
        plan = new FakeTodayPlan { Gate = new TaskCompletionSource() }.Answer(PlanOf());
        outlines.Latest.Enqueue(Ok(WithLessons(LessonStatus.Ready, LessonStatus.WaitingForQuota)));

        var page = Open();

        Assert.Equal(1, plan.Calls);
        Assert.Contains(FeedbackTexts.Outline.CheckAgain, page.Markup);
        plan.Gate.SetResult();
    }

    [Fact]
    public void ThePlan_IsNotAsked_BeforeATextIsReady()
    {
        plan = new FakeTodayPlan().Answer(PlanOf());
        outlines.Latest.Enqueue(Ok(WithLessons(LessonStatus.WaitingForQuota, LessonStatus.Failed)));

        var page = Open();

        Assert.NotNull(page.Find(".lessons-list"));
        Assert.Equal(0, plan.Calls);
        // the wait can go to the self-assessment
        Assert.NotNull(page.Find(".assessment-link"));
    }

    // Content names no lesson for a text the user deleted, nothing comes for it any more.
    [Fact]
    public void ADeletedLesson_IsNotWaitedFor()
    {
        outlines.Latest.Enqueue(Ok(WithLessons(null, LessonStatus.Ready)));

        var page = Open();

        Assert.Equal(
            [FeedbackTexts.Outline.LessonDeleted, FeedbackTexts.Outline.Lessons[LessonStatus.Ready]],
            page.FindAll(".lesson-state").Select(state => state.LastChild!.TextContent));
        Assert.Equal(FeedbackTexts.Outline.AllLessonsDone, page.Find(".lessons-done").TextContent);
        Assert.DoesNotContain(FeedbackTexts.Outline.GoesOn, page.Markup);
        Thread.Sleep(50);
        Assert.Equal(1, outlines.Looks);
    }

    [Fact]
    public void AllLessonsDeleted_LeavesRoomForANewOutline()
    {
        outlines.Latest.Enqueue(Ok(WithLessons(null, null)));

        var page = Open();

        Assert.Empty(page.FindAll(".lessons-list"));
        Assert.Equal(Proposal.Subject, page.Find("#outline-subject").GetAttribute("value"));
    }

    [Fact]
    public void AllLessonsDeletedMeanwhile_SaysSo()
    {
        outlines.Latest.Enqueue(Ok(WithLessons(LessonStatus.Writing, null)));
        outlines.Latest.Enqueue(Ok(WithLessons(null, null)));

        var page = Open();

        page.WaitForAssertion(() => Assert.Equal(FeedbackTexts.Outline.AllLessonsDeleted, page.Find(".lessons-done").TextContent));
    }

    [Fact]
    public void Lessons_AreFollowedWhileTheyAreWritten()
    {
        outlines.Latest.Enqueue(Ok(WithLessons(LessonStatus.Writing, LessonStatus.Waiting)));
        outlines.Latest.Enqueue(Ok(WithLessons(LessonStatus.Questions, LessonStatus.Waiting)));
        outlines.Latest.Enqueue(Ok(WithLessons(LessonStatus.Ready, LessonStatus.Ready)));

        var page = Open();

        page.WaitForAssertion(() => Assert.Equal(FeedbackTexts.Outline.AllLessonsDone, page.Find(".lessons-done").TextContent));
        var looks = outlines.Looks;
        Thread.Sleep(50);
        Assert.Equal(looks, outlines.Looks);
    }

    // AC4 for the texts.
    [Fact]
    public void AFailedLesson_CanBeRetried()
    {
        var failed = WithLessons(LessonStatus.Failed, LessonStatus.Ready);
        outlines.Latest.Enqueue(Ok(failed));
        var page = Open();
        Assert.Contains("Der Text passte nicht.", page.Find(".lesson-reason").TextContent);
        Assert.DoesNotContain(FeedbackTexts.Outline.GoesOn, page.Markup);
        Assert.Equal("Noch einmal: Zelle", page.Find(".lesson-retry").GetAttribute("aria-label"));

        material.Retry(CallOutcome<DocumentInfo>.Ok(new(Guid.NewGuid(), "Zelle", DocumentStatus.Analyzing, DateTimeOffset.UnixEpoch)));
        outlines.Latest.Clear();
        outlines.Latest.Enqueue(Ok(WithLessons(LessonStatus.WaitingForQuota, LessonStatus.Ready)));
        page.Find(".lesson-retry").Click();

        Assert.Equal([failed.Topics[0].Lesson!.DocumentId!.Value], material.Retried);
        Assert.Empty(page.FindAll(".lesson-retry"));
    }

    [Fact]
    public void ARetryThatDoesntGetThrough_SaysSo()
    {
        outlines.Latest.Enqueue(Ok(WithLessons(LessonStatus.Failed, LessonStatus.Ready)));
        var page = Open();

        page.Find(".lesson-retry").Click();

        Assert.Contains(FeedbackTexts.Outline.RetryFailed, page.Find(".lessons-status").TextContent);
        Assert.NotNull(page.Find(".lesson-retry"));
    }

    [Fact]
    public void AGoalThatIsGone_LeadsToTheGoals()
    {
        goals.Loads.Clear();

        var page = Open();

        Assert.Contains(FeedbackTexts.GoalEdit.Gone, page.Find(".outline-status").TextContent);
        Assert.Equal("lernziele", page.Find(".state-actions a").GetAttribute("href"));
    }

    [Fact]
    public void AFailedLoad_CanBeRetried()
    {
        outlines.Latest.Enqueue(CallOutcome<TopicOutline>.Failed());
        outlines.Latest.Enqueue(Ok(Proposal));
        var page = Open();
        Assert.Contains(FeedbackTexts.Outline.LoadFailed, page.Find(".outline-status").TextContent);

        page.Find(".state-actions button").Click();

        Assert.Equal(4, Names(page).Length);
    }

    // Topics come from an AI and from the user, both are only text.
    [Fact]
    public void Names_AreNeverMarkup()
    {
        var page = OpenProposal(Proposal with { Topics = [new("<b>fett</b>", [])] });

        Assert.Empty(page.FindAll("b"));
        Assert.Equal(["<b>fett</b>"], Names(page));
    }

    private void AssertFocused(string referenceId)
    {
        var focus = JSInterop.Invocations.Last(call => call.Identifier == "Blazor._internal.domWrapper.focus");
        Assert.Equal(referenceId, Assert.IsType<ElementReference>(focus.Arguments[0]).Id);
    }

    private static string ReferenceId(IElement element)
    {
        var id = element.Attributes.Single(attribute => attribute.Name.Equals("blazor:elementReference", StringComparison.OrdinalIgnoreCase)).Value;
        Assert.NotEmpty(id);
        return id;
    }

    private static CallOutcome<TopicOutline> Ok(TopicOutline outline) => CallOutcome<TopicOutline>.Ok(outline);

    private static CallOutcome<OutlineConfirmation> Taken() =>
        CallOutcome<OutlineConfirmation>.Ok(new(WithLessons(LessonStatus.WaitingForQuota, LessonStatus.WaitingForQuota)));

    private static TopicOutline WithLessons(LessonStatus? first, LessonStatus? second) => Proposal with
    {
        Confirmed = true,
        Topics = [new("Zelle", ["Kern"], Lesson(first)), new("Genetik", [], Lesson(second))],
    };

    private static OutlineLesson? Lesson(LessonStatus? status) => status is { } known
        ? new(known, Guid.NewGuid(), known == LessonStatus.Failed ? "Der Text passte nicht." : null)
        : null;

    private static TodayPlan PlanOf(params PlanBlock[] blocks) => new(new DateOnly(2026, 12, 26), blocks, null, true, [], []);

    private IRenderedComponent<GoalOutline> OpenProposal(TopicOutline? outline = null)
    {
        outlines.Latest.Enqueue(Ok(outline ?? Proposal));
        return Open();
    }

    private IRenderedComponent<GoalOutline> Open()
    {
        Navigation.NavigateTo(GoalOutline.PathOf(Bio.Id));
        return Render<GoalOutline>(parameters => parameters.Add(page => page.Id, Bio.Id));
    }

    private static void Ask(IRenderedComponent<GoalOutline> page, string weeks)
    {
        page.Find("#outline-weeks").Input(weeks);
        page.Find(".outline-form").Submit();
    }

    private static void Add(IRenderedComponent<GoalOutline> page, string name)
    {
        page.Find("#outline-add-name").Input(name);
        page.Find(".outline-add-form").Submit();
    }

    private static string? Value(IRenderedComponent<GoalOutline> page, string selector) => page.Find(selector).GetAttribute("value");

    private static string Said(IRenderedComponent<GoalOutline> page) => page.Find(".outline-edit-status").TextContent;

    private static string[] Names(IRenderedComponent<GoalOutline> page) => [.. page.FindAll(".outline-name").Select(name => name.TextContent)];

    private static IElement Entry(IRenderedComponent<GoalOutline> page, string name) =>
        page.FindAll(".outline-entry").Single(entry => entry.QuerySelector(".outline-name")!.TextContent == name);

    private static IElement Tool(IRenderedComponent<GoalOutline> page, string name, string button) => Entry(page, name).QuerySelector(button)!;
}