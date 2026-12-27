using Bunit;

using Edvaniq.Client.Core;
using Edvaniq.Client.UI.Feedback;
using Edvaniq.Client.UI.Pages;

using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Client.UnitTests;

// #379: the days from today on with their blocks, an empty week names the next step
public sealed class WeekPlanTests : BunitContext
{
    private const string TraceId = "4bf92f3577b34da6a3ce929d0e0e4736";

    // Wednesday.
    private static readonly DateOnly Today = new(2026, 11, 11);
    private static readonly Guid Photosynthesis = Guid.Parse("5f0c4a3e-1b2d-4c5e-8f9a-0b1c2d3e4f50");
    private static readonly Guid Respiration = Guid.Parse("7b2c3d4e-5f6a-4b7c-9d8e-0f1a2b3c4d5e");

    private static readonly LearningGoalInfo Biology = new(
        Guid.NewGuid(), LearningGoalValues.FreeLearning, "Biologie", null, null, null, "de", null, DateTime.UnixEpoch, InPlan: true);

    private static readonly TopicInfo[] Topics =
    [
        new(Photosynthesis, "Photosynthese", []),
        new(Respiration, "Zellatmung", []),
    ];

    private readonly FakeReturnSignal signal = new();
    private readonly FakeLearningGoals goals = new();
    private readonly FakeLearningMaterial material = new FakeLearningMaterial().Topics(Topics);

    public WeekPlanTests()
    {
        JSInterop.AllowFocusRescue();
        Services.AddSingleton<IReturnSignal>(signal);
    }

    [Theory]
    [InlineData("de-DE")]
    [InlineData("ja-JP")]
    [InlineData("")]
    public void Days_ShowDate_BlocksOrNothing(string culture)
    {
        using var _ = Cultures.Use(culture);
        var page = Render(new FakeWeekPlan().Answer(Week(
            [new PlanBlock(Respiration, 5, BlockKind.Review), new PlanBlock(Photosynthesis, 25, BlockKind.Learn)],
            [],
            [new PlanBlock(Photosynthesis, 1, BlockKind.Learn)])));

        var days = page.FindAll(".week-day");
        Assert.Equal(3, days.Count);
        Assert.Equal(
            ["Heute, Mittwoch, 11. November", "Donnerstag, 12. November", "Freitag, 13. November"],
            page.FindAll(".week-date").Select(date => date.TextContent));
        Assert.Equal(["Zellatmung", "Photosynthese"], days[0].QuerySelectorAll(".week-topic").Select(name => name.TextContent));
        Assert.Equal(FeedbackTexts.Plan.Review, days[0].QuerySelector(".block-kind")!.TextContent);
        Assert.Equal("5 Minuten", days[0].QuerySelector(".week-minutes")!.TextContent);
        Assert.Equal(FeedbackTexts.Week.FreeDay, days[1].QuerySelector(".week-free")!.TextContent);
        Assert.Null(days[1].QuerySelector(".week-blocks"));
        Assert.Equal("1 Minute", days[2].QuerySelector(".week-minutes")!.TextContent);
        Assert.Empty(page.FindAll(".plan-hint"));
        Assert.Empty(page.FindAll(".week-shortened"));
    }

    // #529: only today's exam is tomorrow, a later day counts from itself
    [Fact]
    public void Blocks_SayWhyTheyAreThere_FromTheirOwnDay()
    {
        var tomorrow = new PlanBlock(Photosynthesis, 20, BlockKind.Learn) { Reason = new BlockReason(BlockReasonKind.Exam, 1) };
        var page = Render(new FakeWeekPlan().Answer(Week([tomorrow with { Reason = new BlockReason(BlockReasonKind.Exam, 2) }], [tomorrow])));

        Assert.Equal(["Grund: Prüfung in 2 Tagen", "Grund: Am Tag vor der Prüfung"], page.FindAll(".block-reason").Select(reason => reason.TextContent));
        Assert.Empty(page.FindAll(".block-kind"));
    }

    // Only the next day with blocks stands open, the others say how long they are
    [Fact]
    public void LaterDays_AreFoldedUp_AndOpenOnTheirOwn()
    {
        var page = Render(new FakeWeekPlan()
            .Answer(Week(
                [],
                [new PlanBlock(Respiration, 5, BlockKind.Review), new PlanBlock(Photosynthesis, 25, BlockKind.Learn)],
                [new PlanBlock(Photosynthesis, 20, BlockKind.Learn)]))
            .Answer(Week([], [new PlanBlock(Respiration, 5, BlockKind.Review)], [new PlanBlock(Photosynthesis, 20, BlockKind.Learn)])));
        Assert.Equal([false, true], page.FindAll(".week-blocks").Select(list => list.HasAttribute("hidden")));
        Assert.Equal(["30 Minuten", "20 Minuten"], page.FindAll(".week-sum").Select(sum => sum.TextContent));

        page.FindAll(".week-date button")[1].Click();
        page.FindAll(".week-date button")[0].Click();
        Assert.Equal([true, false], page.FindAll(".week-blocks").Select(list => list.HasAttribute("hidden")));
        Assert.Equal(["false", "true"], page.FindAll(".week-date button").Select(button => button.GetAttribute("aria-expanded")));

        signal.Return();

        page.WaitForAssertion(() => Assert.Equal("5 Minuten", page.Find(".week-sum").TextContent));
        Assert.Equal([true, false], page.FindAll(".week-blocks").Select(list => list.HasAttribute("hidden")));
    }

    [Fact]
    public void OnlyGoal_IsNotNamedAtEveryBlock()
    {
        PlanGoal biology = new(Guid.NewGuid(), "Bio-Klausur");
        var page = Render(new FakeWeekPlan().Answer(
            Week([new PlanBlock(Photosynthesis, 20, BlockKind.Learn, LearningGoalId: biology.Id)]) with { Goals = [biology] }));

        Assert.Empty(page.FindAll(".block-goal"));
    }

    // Each day's list is named by its heading, so a screen reader says which day a block belongs to.
    [Fact]
    public void EachList_IsNamedByItsDay()
    {
        var page = Render(new FakeWeekPlan().Answer(Week([new PlanBlock(Photosynthesis, 20, BlockKind.Learn)])));

        var heading = page.Find(".week-date button");
        Assert.Equal(heading.Id, page.Find(".week-blocks").GetAttribute("aria-labelledby"));
    }

    // AC: shortened topics are marked in words at their blocks and named in the hint below.
    [Fact]
    public void ShortenedTopics_AreMarkedInWords()
    {
        var page = Render(new FakeWeekPlan().Answer(Week(
            [new PlanBlock(Respiration, 5, BlockKind.Review), new PlanBlock(Photosynthesis, 20, BlockKind.Learn)]) with
        {
            ShortenedTopicIds = [Respiration],
        }));

        var blocks = page.FindAll(".week-block");
        Assert.Equal(FeedbackTexts.Week.ShortenedMark, blocks[0].QuerySelector(".week-shortened")!.TextContent);
        Assert.Null(blocks[1].QuerySelector(".week-shortened"));
        Assert.Contains(FeedbackTexts.Plan.Shortened, page.Find(".plan-shortened").TextContent);
        Assert.Equal(["Zellatmung"], page.FindAll(".plan-shortened li").Select(item => item.TextContent));
    }

    // #515: each goal says why, names the topics left out and what the user can do
    [Fact]
    public void OverbookedGoals_SayWhy_AndWhatHelps()
    {
        var bio = new PlanGoal(Biology.Id, "Bio-Klausur", Today.AddDays(9), 9) { Overbooked = new Overbooking(OverbookingCause.Budget, [Respiration]) };
        var physics = new PlanGoal(Guid.NewGuid(), "Physik", Today.AddDays(1), 1) { Overbooked = new Overbooking(OverbookingCause.ExamTooClose, []) };

        var page = Render(new FakeWeekPlan().Answer(Week([new PlanBlock(Photosynthesis, 20, BlockKind.Learn)]) with
        {
            Goals = [bio, physics, new(Guid.NewGuid(), "C# lernen")],
            ShortenedTopicIds = [Respiration, Photosynthesis],
        }));

        var hints = page.FindAll("[role=status] > .plan-overbooked");
        Assert.Equal(2, hints.Count);
        Assert.Equal("Bio-Klausur: Nicht alles passt in deine Lernzeit", hints[0].QuerySelector(".notice-title")!.TextContent);
        Assert.Contains("Mit mehr Lernzeit am Tag passt mehr hinein.", hints[0].TextContent);
        Assert.Contains("Noch ohne Lernzeit:", hints[0].TextContent);
        Assert.Equal(["Zellatmung"], hints[0].QuerySelectorAll("li").Select(item => item.TextContent));
        Assert.Equal(
            [("einstellungen", "Lernzeit anpassen", null), (GoalEdit.PathOf(bio.Id), "Prüfungstermin prüfen", "Prüfungstermin prüfen: Bio-Klausur")],
            hints[0].QuerySelectorAll("a").Select(link => (link.GetAttribute("href"), link.TextContent, link.GetAttribute("aria-label"))));
        Assert.Equal("Physik: Die Prüfung ist schon nah", hints[1].QuerySelector(".notice-title")!.TextContent);
        Assert.DoesNotContain("Noch ohne Lernzeit:", hints[1].TextContent);
        Assert.Equal([GoalEdit.PathOf(physics.Id)], hints[1].QuerySelectorAll("a").Select(link => link.GetAttribute("href")));
        Assert.Equal(["Photosynthese"], page.FindAll(".plan-shortened li").Select(item => item.TextContent));
    }

    [Theory]
    [InlineData(3, 3, null)]
    [InlineData(4, 4, null)]
    [InlineData(5, 3, "Weitere Themen: 2")]
    [InlineData(12, 3, "Weitere Themen: 9")]
    public void ManyTopicsWithoutTime_AreCounted(int count, int named, string? rest)
    {
        var topics = Enumerable.Range(0, count).Select(_ => Guid.NewGuid()).ToList();

        var page = Render(new FakeWeekPlan().Answer(Week([new PlanBlock(Photosynthesis, 20, BlockKind.Learn)]) with
        {
            Goals = [new PlanGoal(Biology.Id, "Bio-Klausur", Today.AddDays(9), 9) { Overbooked = new Overbooking(OverbookingCause.Budget, topics) }],
            ShortenedTopicIds = topics,
        }));

        var items = page.FindAll(".plan-overbooked li").Select(item => item.TextContent).ToList();
        Assert.Equal([.. Enumerable.Repeat(FeedbackTexts.Plan.UnnamedTopic, named), .. rest is null ? Array.Empty<string>() : [rest]], items);
        Assert.Empty(page.FindAll(".plan-shortened"));
    }

    [Fact]
    public void GoalWithoutMaterial_LeadsToTheMaterial()
    {
        goals.List(Biology);

        var page = Render(new FakeWeekPlan().Answer(Week([]) with { Empty = PlanEmpty.NoTopics }));

        var status = page.Find("[role=status]").TextContent;
        Assert.Contains(FeedbackTexts.Week.NoTopics, status);
        Assert.Contains(FeedbackTexts.Plan.NoTopicsHint, status);
        AssertStep(page, "themen", FeedbackTexts.Plan.NoTopicsLink);
    }

    [Theory]
    [InlineData(DocumentStatus.Uploaded)]
    [InlineData(DocumentStatus.Analyzing)]
    public void MaterialInTheAnalysis_IsNamed(DocumentStatus status)
    {
        goals.List(Biology);
        material.Documents(new DocumentInfo(Guid.NewGuid(), "Skript Bio", status, DateTimeOffset.UnixEpoch));

        var page = Render(new FakeWeekPlan().Answer(Week([]) with { Empty = PlanEmpty.NoTopics }));

        Assert.Contains("„Skript Bio“ wird gerade analysiert.", page.Find("[role=status]").TextContent);
        AssertStep(page, "themen", FeedbackTexts.Plan.AnalyzingLink);
    }

    [Fact]
    public void GoalsFailed_KeepTheHintOnTheGoal()
    {
        goals.List(CallOutcome<IReadOnlyList<LearningGoalInfo>>.Failed(TraceId));

        var page = Render(new FakeWeekPlan().Answer(Week([]) with { Empty = PlanEmpty.NoTopics }));

        AssertStep(page, "lernziele/neu", FeedbackTexts.Week.NoTopicsLink);
    }

    [Fact]
    public void WhileTheGoalsLoad_NoStepShows()
    {
        var answer = new TaskCompletionSource<CallOutcome<IReadOnlyList<LearningGoalInfo>>>();
        goals.HoldList = answer.Task;

        var page = Render(new FakeWeekPlan().Answer(Week([]) with { Empty = PlanEmpty.NoTopics }));

        Assert.Empty(page.FindAll(".state-actions"));
        Assert.DoesNotContain(FeedbackTexts.Week.NoTopics, page.Markup);

        answer.SetResult(CallOutcome<IReadOnlyList<LearningGoalInfo>>.Ok([Biology]));

        page.WaitForAssertion(() => AssertStep(page, "themen", FeedbackTexts.Plan.NoTopicsLink));
    }

    [Fact]
    public void PlannedWeek_AsksForNoGoals()
    {
        Render(new FakeWeekPlan().Answer(Week([new PlanBlock(Photosynthesis, 20, BlockKind.Learn)])));

        Assert.Equal(0, goals.ListCalls);
    }

    [Fact]
    public void WithoutTopics_LeadsToANewLearningGoal()
    {
        var page = Render(new FakeWeekPlan().Answer(Week([], []) with { Empty = PlanEmpty.NoTopics }));

        Assert.Contains(FeedbackTexts.Week.NoTopics, page.Find("[role=status]").TextContent);
        var link = page.Find(".state-actions a");
        Assert.Equal("lernziele/neu", link.GetAttribute("href"));
        Assert.Equal(FeedbackTexts.Week.NoTopicsLink, link.TextContent);
        Assert.Empty(page.FindAll(".week-day"));
    }

    [Theory]
    [InlineData(PlanEmpty.QuestionsPending, FeedbackTexts.Plan.QuestionsPending, "themen")]
    [InlineData(PlanEmpty.AllMastered, FeedbackTexts.Week.AllMastered, "themen")]
    [InlineData(PlanEmpty.ExamToday, FeedbackTexts.Plan.ExamDay, "lernziele")]
    [InlineData(PlanEmpty.ExamOver, FeedbackTexts.Plan.ExamOver, "lernziele")]
    [InlineData(null, FeedbackTexts.Week.Nothing, "themen")]
    public void OtherEmptyWeeks_LeadToTheNextStep(PlanEmpty? reason, string title, string href)
    {
        var page = Render(new FakeWeekPlan().Answer(Week([]) with { Empty = reason }));

        Assert.Contains(title, page.Find("[role=status]").TextContent);
        Assert.Equal(href, page.Find(".state-actions a").GetAttribute("href"));
    }

    // #1188 AC2
    [Fact]
    public void Blocks_NameTheirGoal()
    {
        PlanGoal biology = new(Guid.NewGuid(), "Bio-Klausur"), coding = new(Guid.NewGuid(), "C# lernen");
        var page = Render(new FakeWeekPlan().Answer(Week(
            [new PlanBlock(Respiration, 5, BlockKind.Review, LearningGoalId: coding.Id)],
            [new PlanBlock(Photosynthesis, 20, BlockKind.Learn, LearningGoalId: biology.Id)]) with
        { Goals = [biology, coding] }));

        Assert.Equal(["Lernziel: C# lernen", "Lernziel: Bio-Klausur"], page.FindAll(".week-block .block-goal").Select(goal => goal.TextContent));
    }

    [Fact]
    public void LoadFailed_ShowsTheTrace_AndRetries()
    {
        var plans = new FakeWeekPlan()
            .Answer(CallOutcome<WeekPlan>.Failed(TraceId))
            .Answer(Week([new PlanBlock(Photosynthesis, 20, BlockKind.Learn)]));
        var page = Render(plans);
        Assert.Contains(FeedbackTexts.Week.LoadFailed, page.Find("[role=status]").TextContent);
        Assert.Contains(TraceId, page.Find("[role=status]").TextContent);

        page.Find(".state-actions button").Click();

        page.WaitForAssertion(() => Assert.Single(page.FindAll(".week-block")));
    }

    [Fact]
    public void Return_AsksAgain()
    {
        var plans = new FakeWeekPlan()
            .Answer(Week([new PlanBlock(Photosynthesis, 20, BlockKind.Learn)]))
            .Answer(Week([new PlanBlock(Respiration, 20, BlockKind.Learn)]));
        var page = Render(plans);

        signal.Return();

        page.WaitForAssertion(() => Assert.Equal("Zellatmung", page.Find(".week-topic").TextContent));
    }

    private IRenderedComponent<WeekPlanView> Render(FakeWeekPlan plans)
    {
        Services.AddSingleton<IWeekPlan>(plans);
        Services.AddSingleton<ILearningMaterial>(material);
        Services.AddSingleton<ILearningGoals>(goals);
        SetRendererInfo(new RendererInfo("WebAssembly", isInteractive: true));
        return Render<WeekPlanView>();
    }

    private static void AssertStep(IRenderedComponent<WeekPlanView> page, string href, string text)
    {
        var link = page.Find(".state-actions a");
        Assert.Equal((href, text), (link.GetAttribute("href"), link.TextContent));
    }

    private static WeekPlan Week(params PlanBlock[][] days) =>
        new([.. days.Select((blocks, offset) => new PlanDay(Today.AddDays(offset), blocks))], Empty: null, MasteryAvailable: true, [], []);
}