using Bunit;

using Edvaniq.Client.Core;
using Edvaniq.Client.UI.Feedback;
using Edvaniq.Client.UI.Pages;

using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Client.UnitTests;

// #475: questions and summaries can be reported wherever they show, and nothing gets stuck on it
public sealed class ReportTests : BunitContext
{
    private const string TraceId = "4bf92f3577b34da6a3ce929d0e0e4736";

    private static readonly Guid Topic = Guid.NewGuid();
    private static readonly Guid Block = Guid.NewGuid();
    private static readonly AskedQuestion First = Question("Erste Frage?");
    private static readonly AskedQuestion Second = Question("Zweite Frage?");
    private static readonly AskedQuestion Third = Question("Dritte Frage?");

    private readonly List<QuizTally> finished = [];
    private readonly List<NewTopicUnitResult> units = [];

    public ReportTests()
    {
        Services.AddQuietAnswerSync();
        Services.AddSingleton<TimeProvider>(new ManualTime());
        Services.AddSingleton<ILearningMaterial>(new FakeLearningMaterial().Topics(new TopicInfo(Topic, "Photosynthese", [])));
        JSInterop.Mode = JSRuntimeMode.Loose;
    }

    [Fact]
    public void FirstClick_OnlyAsks_AndCancelSendsNothing()
    {
        var quiz = new FakeQuiz().Ask(First);
        var page = Practice(quiz);
        Assert.Equal("Melden", page.Find(".report-open").TextContent);
        Assert.Equal("Frage melden", page.Find(".report-open").GetAttribute("aria-label"));

        page.Find(".report-open").Click();

        Assert.Equal("Was stimmt mit dieser Frage nicht?", page.Find(".report-heading").TextContent);
        Assert.Contains("Wir prüfen sie. Bis dahin blenden wir sie aus. Du kannst das nicht zurücknehmen.", page.Find(".report").TextContent);
        Assert.Equal(
            ["Inhalt stimmt nicht", "Inhalt ist unangemessen", "Ohne Grund melden", "Abbrechen"],
            page.FindAll(".report button").Select(button => button.TextContent.Trim()));
        Assert.Equal(ReferenceId(page.Find(".report-heading")), Focused());

        page.Find(".report-cancel").Click();

        Assert.Empty(page.FindAll(".report"));
        Assert.Equal(ReferenceId(page.Find(".report-open")), Focused());
        Assert.Empty(quiz.Flagged);
    }

    [Theory]
    [InlineData(false, "Wir prüfen sie. Bis dahin blenden wir sie aus. Du kannst das nicht zurücknehmen.")]
    [InlineData(true, "Wir prüfen sie. Bis dahin blenden wir sie aus, auch die Gegenrichtung. Du kannst das nicht zurücknehmen.")]
    public void Card_HasItsOwnWords_AndNamesTheOtherDirection(bool bothDirections, string consequence)
    {
        var button = Render<ReportButton>(parameters => parameters
            .Add(report => report.Kind, ReportKind.Card)
            .Add(report => report.BothDirections, bothDirections)
            .Add(report => report.Send, _ => Task.FromResult(CallOutcome<bool>.Ok(true))));
        Assert.Equal("Karte melden", button.Find(".report-open").GetAttribute("aria-label"));

        button.Find(".report-open").Click();

        Assert.Equal("Was stimmt mit dieser Karte nicht?", button.Find(".report-heading").TextContent);
        Assert.Contains(consequence, button.Find(".report").TextContent);
    }

    [Theory]
    [InlineData("wrong", ReportReason.Wrong)]
    [InlineData("inappropriate", ReportReason.Inappropriate)]
    [InlineData("none", null)]
    public void SecondClick_Reports_AndTheQuestionGoes(string way, ReportReason? reason)
    {
        var quiz = new FakeQuiz().Ask(First).Ask(Second);
        var page = Practice(quiz);
        page.Find("#option-1").Change("1");
        page.Find(".report-open").Click();
        var asking = Focused();

        page.Find($"[data-report={way}]").Click();

        Assert.Equal([(First.QuestionId, reason)], quiz.Flagged);
        Assert.Empty(page.FindAll("legend"));
        Assert.Equal("Du hast diese Frage gemeldet.", page.Find("#quiz-reported-heading").TextContent);
        Assert.Contains("Wir prüfen sie. Bis dahin blenden wir sie aus. Für deinen Lernstand zählt sie nicht.", page.Find(".quiz-reported").TextContent);
        Assert.NotEqual(asking, Focused());

        page.Find(".quiz-actions button").Click();

        Assert.Equal("Zweite Frage?", page.Find("legend").TextContent);
        Assert.Empty(page.FindAll("input[checked]"));
        Assert.Equal(ReferenceId(page.Find("legend")), Focused());
        Assert.NotNull(page.Find(".report-open"));
    }

    [Fact]
    public void AfterTheAnswer_TheFeedbackGoesToo()
    {
        var page = Practice(new FakeQuiz().Ask(First).Ask(Second).Answer(Graded(First, right: false)));
        page.Find(".quiz-reveal").Click();
        Assert.NotNull(page.Find(".quiz-feedback"));

        Report(page);

        Assert.Empty(page.FindAll(".quiz-feedback"));
        Assert.Equal("Nächste Frage", page.Find(".quiz-reported ~ .quiz-actions button").TextContent);
    }

    [Fact]
    public void Practice_WithNothingLeft_SaysSo()
    {
        var page = Practice(new FakeQuiz().Ask(First).Ask(new CallOutcome<AskedQuestion>(CallResult.NotReady)));
        Report(page);

        page.Find(".quiz-actions button").Click();

        var status = page.Find(".quiz-status").TextContent;
        Assert.Contains("Zu diesem Thema gibt es gerade keine weiteren Fragen.", status);
        Assert.Contains("Wähl ein anderes Thema oder lies die Zusammenfassung.", status);
        Assert.Equal(["themen", $"themen/{Topic:D}/zusammenfassung"], page.FindAll(".state-actions a").Select(link => link.GetAttribute("href")));
    }

    [Fact]
    public void Gone_SaysSo_AndGoesOn()
    {
        var page = Practice(new FakeQuiz().Ask(First).Ask(Second).Flag(new CallOutcome<bool>(CallResult.NotFound)));

        Report(page);

        Assert.Equal("Diese Frage gibt es nicht mehr.", page.Find("#quiz-reported-heading").TextContent);
        page.Find(".quiz-actions button").Click();
        Assert.Equal("Zweite Frage?", page.Find("legend").TextContent);
    }

    [Fact]
    public void NotThrough_KeepsTheQuestion_AndASecondTryWorks()
    {
        var quiz = new FakeQuiz().Ask(First).Flag(CallOutcome<bool>.Failed(TraceId)).Flag(CallOutcome<bool>.Ok(true));
        var page = Practice(quiz);

        Report(page);

        var problem = page.Find(".report [role=alert]").TextContent;
        Assert.Contains("Deine Meldung ist nicht angekommen.", problem);
        Assert.Contains("Versuch es noch einmal, dabei kann nichts doppelt passieren.", problem);
        Assert.Contains(TraceId, problem);
        Assert.Equal("Erste Frage?", page.Find("legend").TextContent);

        page.Find("[data-report=wrong]").Click();

        Assert.Equal(2, quiz.Flagged.Count);
        Assert.NotNull(page.Find(".quiz-reported"));
    }

    [Theory]
    [InlineData("Zu viele Anfragen.", "Zu viele Anfragen.")]
    [InlineData(null, CallProblem.TooMany)]
    public void Limit_SaysWhy_AndASecondTryWorks(string? sentence, string shown)
    {
        var quiz = new FakeQuiz()
            .Ask(First)
            .Flag(new CallOutcome<bool>(CallResult.Limited, Messages: sentence is null ? [] : [sentence]))
            .Flag(CallOutcome<bool>.Ok(true));
        var page = Practice(quiz);

        Report(page);

        Assert.Equal(shown, page.Find(".report [role=alert] .report-limited p").TextContent);
        Assert.NotNull(page.Find("legend"));

        page.Find("[data-report=wrong]").Click();

        Assert.NotNull(page.Find(".quiz-reported"));
    }

    // The shell says the rest. The tick stays for after the login.
    [Fact]
    public void LoginEnded_KeepsTheQuestion_AndTheTick()
    {
        var page = Practice(new FakeQuiz().Ask(First).Flag(CallOutcome<bool>.SignedOut));
        page.Find("#option-1").Change("1");

        Report(page);

        Assert.Empty(page.FindAll(".quiz-reported"));
        Assert.Equal("1", page.Find("input[checked]").GetAttribute("value"));
        Assert.Empty(page.Find(".report [role=alert]").Children);
    }

    [Fact]
    public void Escape_ClosesOnlyTheReport_AndKeepsTheTick()
    {
        var quiz = new FakeQuiz().Ask(First);
        var page = Practice(quiz);
        page.Find("#option-1").Change("1");
        page.Find(".report-open").Click();

        page.Find(".report-heading").KeyDown("Escape");

        Assert.Empty(page.FindAll(".report"));
        Assert.Equal(ReferenceId(page.Find(".report-open")), Focused());
        Assert.Equal("1", page.Find("input[checked]").GetAttribute("value"));
        Assert.Empty(quiz.Flagged);
    }

    [Fact]
    public async Task Escape_DoesNothing_WhileTheReportIsSent()
    {
        var quiz = new FakeQuiz().Ask(First);
        quiz.FlagGate = new TaskCompletionSource();
        var page = Practice(quiz);
        await page.Find(".report-open").ClickAsync();
        var report = page.Find("[data-report=wrong]").ClickAsync();

        await page.Find("[data-report=wrong]").KeyDownAsync("Escape");

        Assert.Equal("Wird gemeldet …", page.Find("[data-report=wrong]").TextContent.Trim());
        quiz.FlagGate.SetResult();
        await report;
        Assert.NotNull(page.Find(".quiz-reported"));
    }

    [Fact]
    public async Task DoubleClick_ReportsOnce_AndNoAnswerGetsBetween()
    {
        var quiz = new FakeQuiz().Ask(First);
        quiz.FlagGate = new TaskCompletionSource();
        var page = Practice(quiz);
        page.Find("#option-1").Change("1");
        page.Find(".report-open").Click();

        var report = page.Find("[data-report=wrong]").ClickAsync();
        Assert.Equal("Wird gemeldet …", page.Find("[data-report=wrong]").TextContent.Trim());
        page.Find("[data-report=none]").Click();
        page.Find("form").Submit();
        page.Find(".quiz-reveal").Click();

        Assert.Equal([(First.QuestionId, (ReportReason?)ReportReason.Wrong)], quiz.Flagged);
        Assert.Empty(quiz.Answered);
        Assert.Empty(quiz.Revealed);
        quiz.FlagGate.SetResult();
        await report;
        Assert.NotNull(page.Find(".quiz-reported"));
    }

    // The answer is on its way while the user reports: it still counts for this question.
    [Fact]
    public async Task AnswerOnItsWay_CountsBeforeTheReport()
    {
        var quiz = new FakeQuiz().Answer(Graded(First, right: true));
        quiz.AnswerGate = new TaskCompletionSource();
        var view = Quiz(quiz, First, Second);
        view.Find("#option-1").Change("1");
        var answer = view.Find("form").SubmitAsync();

        await view.Find(".report-open").ClickAsync();
        var report = view.Find("[data-report=wrong]").ClickAsync();
        Assert.Empty(quiz.Flagged);
        quiz.AnswerGate.SetResult();
        await Task.WhenAll(answer, report);

        Assert.NotNull(view.Find(".quiz-reported"));
        await view.Find(".quiz-actions button").ClickAsync();
        Assert.Equal("Frage 2 von 2", view.Find(".block-quiz-progress").TextContent);
        await view.Find(".report-open").ClickAsync();
        await view.Find("[data-report=wrong]").ClickAsync();
        await view.Find(".quiz-actions button").ClickAsync();
        Assert.Equal("1 von 1 Fragen richtig.", view.Find(".block-quiz-tally").TextContent);
    }

    [Fact]
    public void Block_ReportedBeforeTheAnswer_IsNoLongerCounted()
    {
        var view = Quiz(new FakeQuiz().Answer(Graded(Second, right: true)), First, Second, Third);

        Report(view);
        Next(view);

        Assert.Equal("Zweite Frage?", view.Find("legend").TextContent);
        Assert.Equal("Frage 1 von 2", view.Find(".block-quiz-progress").TextContent);
        view.Find("#option-1").Change("1");
        view.Find("form").Submit();
        Report(view);
        Next(view);

        Assert.Equal("Frage 2 von 2", view.Find(".block-quiz-progress").TextContent);
        Report(view);
        Assert.Equal("Zum Ergebnis", view.Find(".quiz-actions button").TextContent);
        Next(view);

        Assert.Equal("1 von 1 Fragen richtig.", view.Find(".block-quiz-tally").TextContent);
        Assert.Equal([new QuizTally(1, 1, 1)], finished);
    }

    // A small pool repeats a question, none of them comes again.
    [Fact]
    public void Block_TheSameQuestionTwice_GoesTwice()
    {
        var view = Quiz(new FakeQuiz(), First, Second, First with { Id = Guid.NewGuid() });

        Report(view);
        Next(view);

        Assert.Equal("Frage 1 von 1", view.Find(".block-quiz-progress").TextContent);
        Assert.Equal("Zweite Frage?", view.Find("legend").TextContent);
    }

    [Fact]
    public void Block_AllReported_SaysSo_AndGoesOn()
    {
        var view = Quiz(new FakeQuiz(), First);

        Report(view);
        Next(view);

        AssertEmptyQuiz(view);
        Assert.Equal(ReferenceId(view.Find("#block-quiz-done-heading")), Focused());
    }

    // The same after a reload: Assessment then brings the quiz without questions.
    [Fact]
    public void Block_AllReported_AfterAReload() => AssertEmptyQuiz(Quiz(new FakeQuiz()));

    [Fact]
    public void Unit_AllChecksReported_CanBeFinished()
    {
        var view = Unit(new FakeQuiz(), Summaries(), First);
        view.Find(".unit-actions button").Click();

        Report(view);
        Next(view);

        Assert.Equal("Es ist keine Checkfrage mehr übrig.", view.Find("#unit-no-checks-heading").TextContent);
        Assert.Contains("Du kannst die Einheit mit der Zusammenfassung abschließen.", view.Find(".unit-no-checks").TextContent);
        Assert.Equal(ReferenceId(view.Find("#unit-no-checks-heading")), Focused());
        view.Find(".unit-actions button").Click();

        Assert.Equal([new NewTopicUnitResult(true, null)], units);
        Assert.Empty(view.FindAll(".unit-tally"));
    }

    [Fact]
    public void Unit_SummaryReadAndReported_CountsAsRead_AndGoesOn()
    {
        var view = Unit(new FakeQuiz().Answer(Graded(First, right: true)), Summaries(), First);

        Report(view);
        AssertSummaryReported(view);
        view.Find(".unit-actions button").Click();
        view.Find(".quiz-reveal").Click();
        Next(view);

        Assert.Equal("Zusammenfassung gelesen.", view.Find(".unit-summary-line").TextContent);
    }

    [Fact]
    public void Unit_SummaryReportedEarlier_WasNotRead()
    {
        var flagged = new TopicSummary(Topic, SummaryLength.Standard, SummaryStatus.Flagged, null, null, true, []);
        var view = Unit(new FakeQuiz().Answer(Graded(First, right: true)), new FakeTopicSummaries().OnRequest(flagged), First);

        view.Find(".unit-actions button").Click();
        view.Find(".quiz-reveal").Click();
        Next(view);

        Assert.Equal("Die Zusammenfassung war diesmal nicht verfügbar.", view.Find(".unit-summary-line").TextContent);
    }

    [Fact]
    public void Summary_Reported_Goes_AndOtherLengthsStay()
    {
        var summaries = Summaries().OnRequest(Ready(SummaryLength.Short, "Kurztext."));
        var page = SummaryPage(summaries);
        page.Find(".report-open").Click();
        Assert.Equal("Was stimmt mit dieser Zusammenfassung nicht?", page.Find(".report-heading").TextContent);

        page.Find("[data-report=inappropriate]").Click();

        Assert.Equal([(Topic, SummaryLength.Standard, (ReportReason?)ReportReason.Inappropriate)], summaries.Flagged);
        AssertSummaryReported(page);
        Assert.Equal(ReferenceId(page.Find(".summary-reported")), Focused());

        Length(page, "Kurz").Click();
        Assert.Equal("Kurztext.", page.Find(".summary-text").TextContent.Trim());
        Assert.NotNull(page.Find(".report-open"));
        Length(page, "Standard").Click();
        Assert.Contains("Du hast diese Zusammenfassung gemeldet.", page.Find(".summary-status").TextContent);
        Assert.Equal([SummaryLength.Standard, SummaryLength.Short], summaries.Requested);
    }

    [Fact]
    public void Summary_Gone_SaysSo_AndCanBeMadeAgain()
    {
        var page = SummaryPage(Summaries().Flag(new CallOutcome<bool>(CallResult.NotFound)));

        Report(page);

        Assert.Contains("Diese Zusammenfassung gibt es nicht mehr.", page.Find(".summary-reported").TextContent);
        Assert.Empty(page.FindAll(".summary-text"));
        page.Find(".state-actions button").Click();
        Assert.Equal("Standardtext.", page.Find(".summary-text").TextContent.Trim());
    }

    // The report belongs to the length it was sent for, whatever shows by then.
    [Fact]
    public async Task Summary_OtherLengthMeanwhile_StaysInView()
    {
        var summaries = Summaries().OnRequest(Ready(SummaryLength.Short, "Kurztext."));
        summaries.FlagGate = new TaskCompletionSource();
        var page = SummaryPage(summaries);
        await page.Find(".report-open").ClickAsync();
        var report = page.Find("[data-report=wrong]").ClickAsync();

        await Length(page, "Kurz").ClickAsync();
        summaries.FlagGate.SetResult();
        await report;

        Assert.Equal("Kurztext.", page.Find(".summary-text").TextContent.Trim());
        await Length(page, "Standard").ClickAsync();
        Assert.Empty(page.FindAll(".summary-text"));
        Assert.Contains("Du hast diese Zusammenfassung gemeldet.", page.Find(".summary-status").TextContent);
    }

    private void AssertEmptyQuiz(IRenderedComponent<BlockQuizView> view)
    {
        Assert.Equal("In diesem Quiz ist keine Frage mehr übrig.", view.Find("#block-quiz-done-heading").TextContent);
        Assert.Contains("Du hast die offenen Fragen gemeldet. Es geht trotzdem weiter.", view.Find(".block-quiz-done").TextContent);
        Assert.Empty(view.FindAll(".block-quiz-tally"));
        Assert.Equal("Weiter", view.Find(".way-on").TextContent);
        Assert.Equal([new QuizTally(0, 0, 0)], finished);
    }

    private static void AssertSummaryReported<T>(IRenderedComponent<T> view)
        where T : IComponent
    {
        Assert.Empty(view.FindAll(".summary-text"));
        Assert.Contains("Du hast diese Zusammenfassung gemeldet.", view.Find(".summary-reported").TextContent);
        Assert.Contains("Wir prüfen sie. Bis dahin blenden wir sie aus.", view.Find(".summary-reported").TextContent);
    }

    private static void Report<T>(IRenderedComponent<T> view, string way = "wrong")
        where T : IComponent
    {
        view.Find(".report-open").Click();
        view.Find($"[data-report={way}]").Click();
    }

    private static void Next<T>(IRenderedComponent<T> view)
        where T : IComponent => view.Find(".quiz-actions button:not([type=submit]):not(.quiz-reveal)").Click();

    private IRenderedComponent<Practice> Practice(FakeQuiz quiz)
    {
        Services.AddSingleton<IQuiz>(quiz);
        SetRendererInfo(new RendererInfo("WebAssembly", isInteractive: true));
        return Render<Practice>(parameters => parameters.Add(p => p.TopicId, Topic));
    }

    private IRenderedComponent<BlockQuizView> Quiz(FakeQuiz quiz, params AskedQuestion[] questions)
    {
        Services.AddSingleton<IQuiz>(quiz);
        Services.AddSingleton<IBlockQuiz>(new FakeBlockQuiz().Open(new BlockQuiz(
            Guid.NewGuid(),
            Block,
            Topic,
            [.. questions.Select(asked => new BlockQuizQuestion(asked.Id, Topic, asked.QuestionId, asked.Text, asked.Options, 1, false, null))],
            false)));
        SetRendererInfo(new RendererInfo("WebAssembly", isInteractive: true));
        return Render<BlockQuizView>(parameters => parameters
            .Add(p => p.TopicId, Topic)
            .Add(p => p.BlockId, Block)
            .Add(p => p.OnFinished, tally => finished.Add(tally))
            .Add(p => p.AfterDone, "<button class=\"way-on\">Weiter</button>"));
    }

    private IRenderedComponent<NewTopicUnitView> Unit(FakeQuiz quiz, FakeTopicSummaries summaries, params AskedQuestion[] questions)
    {
        Services.AddSingleton<IQuiz>(quiz);
        Services.AddSingleton<ITopicSummaries>(summaries);
        Services.AddSingleton<ICheckQuestions>(new FakeCheckQuestions().Start(
            new CheckQuestions(Topic, true, [.. questions.Select(asked => new CheckQuestion(asked))])));
        SetRendererInfo(new RendererInfo("WebAssembly", isInteractive: true));
        return Render<NewTopicUnitView>(parameters => parameters
            .Add(p => p.TopicId, Topic)
            .Add(p => p.SessionId, Guid.NewGuid())
            .Add(p => p.OnFinished, result => units.Add(result)));
    }

    private IRenderedComponent<Summary> SummaryPage(FakeTopicSummaries summaries)
    {
        Services.AddSingleton<ITopicSummaries>(summaries);
        SetRendererInfo(new RendererInfo("WebAssembly", isInteractive: true));
        return Render<Summary>(parameters => parameters.Add(p => p.TopicId, Topic));
    }

    private static AngleSharp.Dom.IElement Length(IRenderedComponent<Summary> page, string label) =>
        page.FindAll(".summary-length").Single(button => button.TextContent.Trim() == label);

    private static FakeTopicSummaries Summaries() => new FakeTopicSummaries().OnRequest(Ready(SummaryLength.Standard, "Standardtext."));

    private static TopicSummary Ready(SummaryLength length, string text) => new(Topic, length, SummaryStatus.Ready, text, null, true, []);

    private static AskedQuestion Question(string text) => new(Guid.NewGuid(), Topic, Guid.NewGuid(), text, ["Nein", "Ja"], 1);

    private static GradedAnswer Graded(AskedQuestion asked, bool right) => new(asked.Id, right ? 1 : 0, right, 1, "Weil.", 1000);

    private string Focused() => Assert.IsType<ElementReference>(
        JSInterop.Invocations.Last(invocation => invocation.Identifier.EndsWith("focus", StringComparison.Ordinal)).Arguments[0]).Id;

    private static string ReferenceId(AngleSharp.Dom.IElement element) => element.Attributes
        .Single(attribute => attribute.Name.Equals("blazor:elementReference", StringComparison.OrdinalIgnoreCase)).Value;
}