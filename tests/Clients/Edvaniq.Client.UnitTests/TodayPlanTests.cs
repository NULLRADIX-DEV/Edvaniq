using Bunit;

using Edvaniq.Client.Core;
using Edvaniq.Client.UI.Feedback;
using Edvaniq.Client.UI.Pages;

using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Client.UnitTests;

// #212: Home shows today's plan as a list, says what to do next when it's empty, and shows the new plan after an answer.
public sealed class TodayPlanTests : BunitContext
{
    private const string TraceId = "4bf92f3577b34da6a3ce929d0e0e4736";

    private static readonly DateOnly Today = new(2026, 11, 11);
    private static readonly Guid Photosynthesis = Guid.Parse("5f0c4a3e-1b2d-4c5e-8f9a-0b1c2d3e4f50");
    private static readonly Guid LightReaction = Guid.Parse("6a1b2c3d-4e5f-4a6b-8c7d-9e0f1a2b3c4d");
    private static readonly Guid Respiration = Guid.Parse("7b2c3d4e-5f6a-4b7c-9d8e-0f1a2b3c4d5e");

    private static readonly Guid Biology = Guid.Parse("2b3c4d5e-6f7a-4b8c-9d0e-1f2a3b4c5d6e");

    private static readonly TopicInfo[] Topics =
    [
        new(Photosynthesis, "Photosynthese", [new SubtopicInfo(LightReaction, "Lichtreaktion")]),
        new(Respiration, "Zellatmung", []),
    ];

    private readonly FakeReturnSignal signal = new();

    public TodayPlanTests()
    {
        Services.AddQuietAnswerSync();
        JSInterop.AllowFocusRescue();
        Services.AddSingleton<IReturnSignal>(signal);
    }

    [Fact]
    public void Blocks_ShowName_KindAndMinutes_AndLeadToPractice()
    {
        var page = Render(new FakeTodayPlan().Answer(Plan(
            new PlanBlock(Respiration, 15, BlockKind.Review),
            new PlanBlock(LightReaction, 20, BlockKind.Learn),
            new PlanBlock(Photosynthesis, 1, BlockKind.Learn))));

        var blocks = page.FindAll(".plan-block");
        Assert.Equal(3, blocks.Count);
        Assert.Equal("Zellatmung", blocks[0].QuerySelector(".plan-topic")!.TextContent);
        Assert.Equal(FeedbackTexts.Plan.Review, blocks[0].QuerySelector(".block-kind")!.TextContent);
        Assert.Equal("15 Minuten", blocks[0].QuerySelector(".plan-minutes")!.TextContent);
        Assert.Equal("Lichtreaktion", blocks[1].QuerySelector(".plan-topic")!.TextContent);
        Assert.Equal(FeedbackTexts.Plan.Learn, blocks[1].QuerySelector(".block-kind")!.TextContent);
        Assert.Equal("1 Minute", blocks[2].QuerySelector(".plan-minutes")!.TextContent);
        Assert.Equal($"themen/{Respiration:D}/ueben", blocks[0].QuerySelector("a")!.GetAttribute("href"));
        Assert.Contains("„Zellatmung“", blocks[0].QuerySelector("a")!.TextContent);
        Assert.Empty(page.FindAll(".plan-hint"));
    }

    // A kind Planning added later shows no kind rather than a wrong one, and a topic Knowledge doesn't name stays in.
    [Fact]
    public void UnknownKindAndTopic_StayInTheList_WithoutGuessing()
    {
        var unknown = Guid.NewGuid();
        var page = Render(new FakeTodayPlan().Answer(Plan(new PlanBlock(unknown, 10, Kind: null))));

        var block = page.Find(".plan-block");
        Assert.Equal(FeedbackTexts.Plan.UnnamedTopic, block.QuerySelector(".plan-topic")!.TextContent);
        Assert.Null(block.QuerySelector(".block-kind"));
        Assert.Equal("10 Minuten", block.QuerySelector(".plan-minutes")!.TextContent);
    }

    // #529: the reason stands for the kind, done or not
    [Fact]
    public void Blocks_SayWhyTheyAreThere()
    {
        var page = Render(new FakeTodayPlan().Answer(Plan(
            new PlanBlock(Respiration, 15, BlockKind.Review, Done: true) { Reason = new BlockReason(BlockReasonKind.Due) },
            new PlanBlock(Respiration, 15, BlockKind.Review, Done: true),
            new PlanBlock(LightReaction, 20, BlockKind.Learn) { Reason = new BlockReason(BlockReasonKind.Exam, 3) })));

        Assert.Equal(
            ["Erledigt Grund: Wiederholung fällig", "Erledigt Wiederholen", "Grund: Prüfung in 3 Tagen"],
            page.FindAll(".plan-details").Select(details => string.Join(' ', details.Children.Select(part => part.TextContent))));
    }

    // #396: an open block leads into its session, a done one or one without an id has no link
    [Fact]
    public void OpenBlocks_LeadIntoTheirSession()
    {
        Guid open = Guid.Parse("3c4d5e6f-7a8b-4c9d-8e0f-1a2b3c4d5e01"), done = Guid.Parse("3c4d5e6f-7a8b-4c9d-8e0f-1a2b3c4d5e02");
        var page = Render(new FakeTodayPlan().Answer(Plan(
            new PlanBlock(Respiration, 15, BlockKind.Review, Done: true, Id: done),
            new PlanBlock(LightReaction, 20, BlockKind.Learn, Id: open),
            new PlanBlock(Photosynthesis, 10, BlockKind.Learn))));

        var blocks = page.FindAll(".plan-block");
        Assert.Empty(blocks[0].QuerySelectorAll(".learn-link"));
        var learn = Assert.Single(blocks[1].QuerySelectorAll(".learn-link"));
        Assert.Equal($"lernen/{open:D}", learn.GetAttribute("href"));
        Assert.Equal("Lernen zu „Lichtreaktion“", learn.TextContent);
        Assert.Empty(blocks[2].QuerySelectorAll(".learn-link"));
        Assert.All(blocks, block => Assert.Single(block.QuerySelectorAll(".practice-link")));
    }

    // AC1: back from practice the plan is asked anew and shows the new order, without a loading hint in between.
    [Fact]
    public void AfterAnAnswer_TheReturnShowsTheNewPlan()
    {
        var plans = new FakeTodayPlan()
            .Answer(Plan(new PlanBlock(Photosynthesis, 20, BlockKind.Learn), new PlanBlock(Respiration, 20, BlockKind.Learn)))
            .Answer(Plan(new PlanBlock(Respiration, 25, BlockKind.Learn), new PlanBlock(Photosynthesis, 15, BlockKind.Learn)));
        var page = Render(plans);
        Assert.Equal(["Photosynthese", "Zellatmung"], page.FindAll(".plan-topic").Select(name => name.TextContent));

        signal.Return();

        page.WaitForAssertion(() => Assert.Equal(["Zellatmung", "Photosynthese"], page.FindAll(".plan-topic").Select(name => name.TextContent)));
        Assert.Equal(["25 Minuten", "15 Minuten"], page.FindAll(".plan-minutes").Select(minutes => minutes.TextContent));
        Assert.Equal(2, plans.Calls);
    }

    // AC1: opening Home again, the way back from the practice page, asks anew too.
    [Fact]
    public async Task EachVisit_AsksAnew()
    {
        var plans = new FakeTodayPlan()
            .Answer(Plan(new PlanBlock(Photosynthesis, 20, BlockKind.Learn)))
            .Answer(Plan(new PlanBlock(Respiration, 20, BlockKind.Review)));
        Render(plans);
        await DisposeComponentsAsync();

        var page = Render<TodayPlanView>();

        Assert.Equal("Zellatmung", page.Find(".plan-topic").TextContent);
        Assert.Equal(2, plans.Calls);
    }

    // AC2: each reason for an empty plan names the next step and leads there with one click.
    [Theory]
    [InlineData(PlanEmpty.NoTopics, FeedbackTexts.Plan.NoTopics, FeedbackTexts.Plan.NoTopicsLink, "themen")]
    [InlineData(PlanEmpty.QuestionsPending, FeedbackTexts.Plan.QuestionsPending, FeedbackTexts.Plan.QuestionsPendingLink, "themen")]
    [InlineData(PlanEmpty.AllMastered, FeedbackTexts.Plan.AllMastered, FeedbackTexts.Plan.AllMasteredLink, "themen")]
    [InlineData(PlanEmpty.ExamToday, FeedbackTexts.Plan.ExamDay, FeedbackTexts.Plan.ToGoals, "lernziele")]
    [InlineData(PlanEmpty.ExamOver, FeedbackTexts.Plan.ExamOver, FeedbackTexts.Plan.ToGoals, "lernziele")]
    [InlineData(null, FeedbackTexts.Plan.Nothing, FeedbackTexts.Plan.NothingLink, "themen")]
    public void EmptyPlan_ShowsTheNextStep(PlanEmpty? reason, string title, string link, string href)
    {
        var page = Render(new FakeTodayPlan().Answer(Plan() with { Empty = reason }));

        var status = page.Find("[role=status]");
        Assert.Contains(title, status.QuerySelector(".empty-state")!.TextContent);
        // The step goes below the live region, so its focus doesn't move with the region.
        Assert.Null(status.QuerySelector("a"));
        var next = page.Find(".state-actions a.button");
        Assert.Equal(link, next.TextContent);
        Assert.Equal(href, next.GetAttribute("href"));
        Assert.Empty(page.FindAll(".plan-block"));
    }

    // #558: a single goal goes on at its start, with several nobody knows which one is meant
    [Theory]
    [InlineData(PlanEmpty.NoTopics, 1)]
    [InlineData(PlanEmpty.NoTopics, 2)]
    [InlineData(PlanEmpty.QuestionsPending, 1)]
    [InlineData(PlanEmpty.QuestionsPending, 2)]
    public void NothingToLearnYet_LeadsToTheStartOfASingleGoal(PlanEmpty reason, int count)
    {
        var goals = Enumerable.Range(1, count).Select(number => new PlanGoal(Guid.NewGuid(), $"Ziel {number}")).ToList();

        var page = Render(new FakeTodayPlan().Answer(Plan() with { Empty = reason, Goals = goals }));

        Assert.Equal(
            count == 1 ? GoalStartPage.PathOf(goals[0].Id) : "themen",
            page.Find(".state-actions a.button").GetAttribute("href"));
    }

    // Questions on their way: the empty plan already says it, no second hint with the same topics.
    [Fact]
    public void QuestionsPending_HasNoSecondHint()
    {
        var page = Render(new FakeTodayPlan().Answer(Plan() with { Empty = PlanEmpty.QuestionsPending, NotReadyTopicIds = [Photosynthesis] }));

        Assert.Empty(page.FindAll(".plan-not-ready"));
    }

    [Fact]
    public void WithoutMastery_SaysTheOrderIsProvisional()
    {
        var page = Render(new FakeTodayPlan().Answer(Plan(new PlanBlock(Photosynthesis, 20, BlockKind.Learn)) with { MasteryAvailable = false }));

        Assert.Contains(FeedbackTexts.Plan.MasteryUnavailable, page.Find(".plan-mastery").TextContent);
        Assert.Single(page.FindAll(".plan-block"));
    }

    // #466
    [Fact]
    public void WithoutCards_TheFirstOpenReviewSaysSo()
    {
        var plan = Plan(
            new PlanBlock(LightReaction, 5, BlockKind.Review, Done: true, Id: Guid.NewGuid()),
            new PlanBlock(Photosynthesis, 5, BlockKind.Review, Id: Guid.NewGuid()),
            new PlanBlock(Respiration, 5, BlockKind.Review, Id: Guid.NewGuid()));

        var page = Render(new FakeTodayPlan().Answer(plan with { CardsAvailable = false }));

        var hint = Assert.Single(page.FindAll(".plan-cards"));
        Assert.Equal(FeedbackTexts.Plan.CardsUnavailable, hint.TextContent);
        Assert.Contains("Photosynthese", hint.Closest("li")!.TextContent);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void WithCardsOrWithoutAnOpenReview_ThePlanSaysNothing(bool cardsAvailable, bool reviewDone)
    {
        var plan = Plan(new PlanBlock(Photosynthesis, 5, BlockKind.Review, reviewDone), new PlanBlock(Respiration, 15, BlockKind.Learn));

        Assert.Empty(Render(new FakeTodayPlan().Answer(plan with { CardsAvailable = cardsAvailable })).FindAll(".plan-cards"));
    }

    [Fact]
    public void ShortenedAndNotReadyTopics_AreNamed()
    {
        var page = Render(new FakeTodayPlan().Answer(Plan(new PlanBlock(Photosynthesis, 20, BlockKind.Learn)) with
        {
            ShortenedTopicIds = [Respiration],
            NotReadyTopicIds = [LightReaction],
        }));

        var shortened = page.Find(".plan-shortened");
        Assert.Contains(FeedbackTexts.Plan.Shortened, shortened.TextContent);
        Assert.Equal(["Zellatmung"], shortened.QuerySelectorAll("li").Select(item => item.TextContent));
        var notReady = page.Find(".plan-not-ready");
        Assert.Contains(FeedbackTexts.Plan.NotReady, notReady.TextContent);
        Assert.Equal(["Lichtreaktion"], notReady.QuerySelectorAll("li").Select(item => item.TextContent));
        Assert.Empty(page.FindAll(".plan-mastery"));
    }

    // A failed call shows the trace and a retry, which then brings the plan.
    [Fact]
    public void Failure_ShowsTheProblem_AndRetryBringsThePlan()
    {
        var plans = new FakeTodayPlan()
            .Answer(CallOutcome<TodayPlan>.Failed(TraceId))
            .Answer(Plan(new PlanBlock(Photosynthesis, 20, BlockKind.Learn)));
        var page = Render(plans);
        Assert.Contains(FeedbackTexts.Plan.LoadFailed, page.Find("[role=status]").TextContent);
        Assert.Contains(TraceId, page.Find("[role=status]").TextContent);
        Assert.Equal(FeedbackTexts.Connection.Retry, page.Find("button").TextContent);

        page.Find("button").Click();

        page.WaitForAssertion(() => Assert.Equal("Photosynthese", page.Find(".plan-topic").TextContent));
    }

    // Without the names the list would be no use, so a failed topic call counts as a failed load.
    [Fact]
    public void TopicsFailing_IsAFailedLoad()
    {
        var page = Render(
            new FakeTodayPlan().Answer(Plan(new PlanBlock(Photosynthesis, 20, BlockKind.Learn))),
            new FakeLearningMaterial().Topics(CallOutcome<IReadOnlyList<TopicInfo>>.Failed()));

        Assert.Contains(FeedbackTexts.Plan.LoadFailed, page.Find("[role=status]").TextContent);
        Assert.Empty(page.FindAll(".plan-block"));
    }

    // The shell says the login ran out (#197), the plan adds nothing of its own: no hint, no error, no link.
    [Fact]
    public void SignedOut_ShowsNothingOfItsOwn()
    {
        var page = Render(new FakeTodayPlan().Answer(CallOutcome<TodayPlan>.SignedOut));

        Assert.Equal("", page.Find("[role=status]").TextContent.Trim());
        Assert.Empty(page.FindAll(".plan-block"));
        Assert.Empty(page.FindAll("a"));
        Assert.Empty(page.FindAll("button"));
    }

    // A plan already shown stays when the login runs out on a return.
    [Fact]
    public void SignedOut_OnReturn_KeepsThePlan()
    {
        var plans = new FakeTodayPlan()
            .Answer(Plan(new PlanBlock(Photosynthesis, 20, BlockKind.Learn)))
            .Answer(CallOutcome<TodayPlan>.SignedOut);
        var page = Render(plans);

        signal.Return();

        page.WaitForAssertion(() => Assert.Equal(2, plans.Calls));
        Assert.Equal("Photosynthese", page.Find(".plan-topic").TextContent);
        Assert.DoesNotContain(FeedbackTexts.Plan.LoadFailed, page.Find("[role=status]").TextContent);
    }

    // #382 AC1: the minutes in the heading are those of the list.
    [Fact]
    public void Summary_IsTheMinutesAndBlocksOfThePlan()
    {
        var page = Render(new FakeTodayPlan().Answer(Plan(
            new PlanBlock(Respiration, 5, BlockKind.Review),
            new PlanBlock(LightReaction, 15, BlockKind.Learn),
            new PlanBlock(Photosynthesis, 10, BlockKind.Learn))));

        Assert.Equal("Heute 30\u00a0Minuten", page.Find("h1").TextContent);
        Assert.Empty(page.FindAll(".today-exam"));
    }

    [Fact]
    public void Heading_OfOneMinute_SaysMinute()
    {
        var page = Render(new FakeTodayPlan().Answer(Plan(new PlanBlock(Respiration, 1, BlockKind.Review))));

        Assert.Equal("Heute 1\u00a0Minute", page.Find("h1").TextContent);
    }

    // #382 AC2: the countdown comes with an exam and says the date in German, whatever the culture; without one it is not
    // there. The number is Planning's, the client counts nothing.
    [Theory]
    [InlineData(110, "Noch 110 Tage bis zur Prüfung „Bio-Klausur“ am 1. März 2027")]
    [InlineData(1, "Morgen ist die Prüfung „Bio-Klausur“, am 1. März 2027")]
    [InlineData(0, "Heute ist die Prüfung „Bio-Klausur“")]
    public void Countdown_ComesWithAnExam(int days, string says)
    {
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo("ja-JP");
        try
        {
            var page = Render(new FakeTodayPlan().Answer(
                Plan(new PlanBlock(Respiration, 10, BlockKind.Learn)) with { Goals = [Exam(days)] }));

            Assert.Equal(says, page.Find(".today-exam").TextContent);
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = culture;
        }
    }

    // Also on a day without blocks, then without a summary of nothing.
    [Fact]
    public void Countdown_AlsoOnAnEmptyDay()
    {
        var page = Render(new FakeTodayPlan().Answer(
            Plan() with { Empty = PlanEmpty.AllMastered, Goals = [Exam(3)] }));

        Assert.Equal("Noch 3 Tage bis zur Prüfung „Bio-Klausur“ am 1. März 2027", page.Find(".today-exam").TextContent);
        Assert.Equal("Heute", page.Find("h1").TextContent);
    }

    // #1188: only the next exam counts down, one that is over or later stays out
    [Fact]
    public void Countdown_IsForTheNextExam()
    {
        var page = Render(new FakeTodayPlan().Answer(Plan(new PlanBlock(Respiration, 10, BlockKind.Learn)) with
        {
            Goals =
            [
                new(Guid.NewGuid(), "Vorbei", new DateOnly(2026, 11, 1)),
                Exam(110) with { Id = Guid.NewGuid(), Name = "Später" },
                new(Guid.NewGuid(), "C# lernen"),
                Exam(3),
            ],
        }));

        Assert.Equal("Noch 3 Tage bis zur Prüfung „Bio-Klausur“ am 1. März 2027", Assert.Single(page.FindAll(".today-exam")).TextContent);
    }

    [Fact]
    public void Countdown_NamesBothExamsOfTheSameDay()
    {
        var page = Render(new FakeTodayPlan().Answer(
            Plan() with { Empty = PlanEmpty.ExamToday, Goals = [Exam(0), Exam(0) with { Id = Guid.NewGuid(), Name = "Mathe" }] }));

        Assert.Equal(
            ["Heute ist die Prüfung „Bio-Klausur“", "Heute ist die Prüfung „Mathe“"],
            page.FindAll(".today-exam").Select(line => line.TextContent));
    }

    // #1188 AC2: each block names its goal, one without a name shows none
    [Fact]
    public void Blocks_NameTheirGoal()
    {
        var other = new PlanGoal(Guid.NewGuid(), "C# lernen");
        var page = Render(new FakeTodayPlan().Answer(Plan(
            new PlanBlock(Respiration, 5, BlockKind.Review, LearningGoalId: other.Id),
            new PlanBlock(Photosynthesis, 15, BlockKind.Learn, LearningGoalId: Biology),
            new PlanBlock(LightReaction, 10, BlockKind.Learn, LearningGoalId: Guid.NewGuid())) with
        { Goals = [Exam(3), other] }));

        var blocks = page.FindAll(".plan-block");
        Assert.Equal("Lernziel: C# lernen", blocks[0].QuerySelector(".block-goal")!.TextContent);
        Assert.Equal("Lernziel: Bio-Klausur", blocks[1].QuerySelector(".block-goal")!.TextContent);
        Assert.Equal("Lernziel: ", blocks[1].QuerySelector(".block-goal .visually-hidden")!.TextContent);
        Assert.Null(blocks[2].QuerySelector(".block-goal"));
    }

    // #382 AC3: back on the page the summary follows the new plan.
    [Fact]
    public void Return_BringsTheNewSummary()
    {
        var plans = new FakeTodayPlan()
            .Answer(Plan(new PlanBlock(Respiration, 20, BlockKind.Learn)) with { Goals = [Exam(2)] })
            .Answer(Plan(new PlanBlock(Respiration, 20, BlockKind.Learn), new PlanBlock(Photosynthesis, 10, BlockKind.Learn)) with
            {
                Goals = [Exam(1)],
            });
        var page = Render(plans);
        Assert.Equal("Heute 20\u00a0Minuten", page.Find("h1").TextContent);

        signal.Return();

        page.WaitForAssertion(() => Assert.Equal("Heute 30\u00a0Minuten", page.Find("h1").TextContent));
        Assert.Equal("Morgen ist die Prüfung „Bio-Klausur“, am 1. März 2027", page.Find(".today-exam").TextContent);
    }

    // #382 AC4: without a connection there is no summary of an old plan, only the problem and the retry.
    [Fact]
    public void Failure_ShowsNoSummary_RetryBringsIt()
    {
        var plans = new FakeTodayPlan()
            .Answer(CallOutcome<TodayPlan>.Failed())
            .Answer(Plan(new PlanBlock(Photosynthesis, 20, BlockKind.Learn)));
        var page = Render(plans);
        Assert.Empty(page.FindAll(".today-summary"));

        page.Find("button").Click();

        page.WaitForAssertion(() => Assert.Equal("Heute 20\u00a0Minuten", page.Find("h1").TextContent));
    }

    private IRenderedComponent<TodayPlanView> Render(FakeTodayPlan plans, FakeLearningMaterial? material = null)
    {
        Services.AddSingleton<ITodayPlan>(plans);
        Services.AddSingleton<ILearningGoals>(FakeLearningGoals.WithOne());
        Services.AddSingleton<ILearningMaterial>(material ?? new FakeLearningMaterial().Topics(Topics));
        SetRendererInfo(new RendererInfo("WebAssembly", isInteractive: true));
        return Render<TodayPlanView>();
    }

    // #515: one line says why and leads on
    [Theory]
    [InlineData(OverbookingCause.Budget, "Für „Bio-Klausur“ ist mehr zu lernen, als bis zur Prüfung in deine Lernzeit passt.", "Lernzeit anpassen")]
    [InlineData(OverbookingCause.ExamTooClose, "Die Prüfung zu „Bio-Klausur“ ist schon nah. Dein Plan setzt auf Wiederholen.", "Prüfungstermin prüfen")]
    public void OverbookedGoal_GetsOneLine_ThatLeadsOn(OverbookingCause cause, string text, string link)
    {
        var goal = Exam(5) with { Overbooked = new Overbooking(cause, [Respiration]) };

        var page = Render(new FakeTodayPlan().Answer(Plan(new PlanBlock(Photosynthesis, 20, BlockKind.Learn)) with
        {
            Goals = [goal, new(Guid.NewGuid(), "C# lernen")],
            ShortenedTopicIds = [Respiration],
        }));

        var line = Assert.Single(page.FindAll("[role=status] > .overbooked-line"));
        Assert.Equal(text, line.QuerySelector("span")!.TextContent);
        var way = Assert.Single(line.QuerySelectorAll("a"));
        Assert.Equal(
            (link, cause == OverbookingCause.Budget ? "einstellungen" : GoalEdit.PathOf(goal.Id), cause == OverbookingCause.Budget ? null : $"{link}: Bio-Klausur"),
            (way.TextContent, way.GetAttribute("href"), way.GetAttribute("aria-label")));
        Assert.Empty(page.FindAll(".plan-shortened"));
    }

    // The sentence has no singular, one goal has its own
    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public void SeveralOverbookedGoals_ShareALine_ThatLeadsToThePlan(int count)
    {
        var goals = Enumerable.Range(0, count)
            .Select(_ => Exam(5) with { Id = Guid.NewGuid(), Overbooked = new Overbooking(OverbookingCause.Budget, []) });

        var page = Render(new FakeTodayPlan().Answer(Plan(new PlanBlock(Photosynthesis, 20, BlockKind.Learn)) with { Goals = [.. goals] }));

        var line = Assert.Single(page.FindAll(".overbooked-line"));
        Assert.Equal($"Bei {count} Lernzielen passt bis zur Prüfung nicht alles in deine Lernzeit.", line.QuerySelector("span")!.TextContent);
        Assert.Equal(("plan", "Im Plan ansehen"), (line.QuerySelector("a")!.GetAttribute("href"), line.QuerySelector("a")!.TextContent));
    }

    // Home has room for one, the plan still names the goal
    [Fact]
    public void MissingCards_GoBeforeTheOverbookedGoal()
    {
        var page = Render(new FakeTodayPlan().Answer(Plan(new PlanBlock(Photosynthesis, 5, BlockKind.Review, Id: Guid.NewGuid())) with
        {
            CardsAvailable = false,
            Goals = [Exam(5) with { Overbooked = new Overbooking(OverbookingCause.Budget, []) }],
        }));

        Assert.Single(page.FindAll(".plan-cards"));
        Assert.Empty(page.FindAll(".overbooked-line"));
    }

    [Fact]
    public void GoalThatFits_GetsNoLine_AndOtherTopicsAreStillNamed()
    {
        var page = Render(new FakeTodayPlan().Answer(Plan(new PlanBlock(Photosynthesis, 20, BlockKind.Learn)) with
        {
            Goals = [Exam(5) with { MinutesToday = 20 }],
            ShortenedTopicIds = [Respiration],
        }));

        Assert.Empty(page.FindAll(".overbooked-line"));
        Assert.Equal(["Zellatmung"], page.FindAll(".plan-shortened li").Select(item => item.TextContent));
    }

    private static PlanGoal Exam(int days) => new(Biology, "Bio-Klausur", new DateOnly(2027, 3, 1), days);

    private static TodayPlan Plan(params PlanBlock[] blocks) => new(Today, blocks, Empty: null, MasteryAvailable: true, [], []);
}