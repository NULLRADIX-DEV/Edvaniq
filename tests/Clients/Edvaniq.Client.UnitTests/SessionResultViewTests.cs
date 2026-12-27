using Bunit;

using Edvaniq.Client.Core;
using Edvaniq.Client.UI.Feedback;
using Edvaniq.Client.UI.Pages;
using Edvaniq.Client.UI.Shell;

using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Client.UnitTests;

// #406, #405: the closing screen of a session, mastery only once complete, never an old one
public sealed class SessionResultViewTests : BunitContext
{
    private static readonly Guid Session = Guid.Parse("0b6f7a1e-6a5d-4a8e-9a11-2b9f1c3d4e01");
    private static readonly Guid Topic = Guid.Parse("5f0c4a3e-1b2d-4c5e-8f9a-0b1c2d3e4f50");
    private static readonly Guid NextTopic = Guid.Parse("7b2c3d4e-5f6a-4b7c-9d8e-0f1a2b3c4d5e");
    private static readonly Guid NextBlockId = Guid.Parse("3c4d5e6f-7a8b-4c9d-8e0f-1a2b3c4d5e02");

    // A26: most answers not right, goal open, second block next, all four parts said kindly
    [Fact]
    public void ManyMistakes_ShowsResultMasteryGoalAndNextBlock()
    {
        var page = Render(Ok(Report(correct: 1, before: 50, after: 42)));

        Assert.Equal(FeedbackTexts.For(SessionResult.ManyMistakes).Title, page.Find(".session-result-title").TextContent);
        Assert.Equal(FeedbackTexts.For(SessionResult.ManyMistakes).Body, page.Find(".session-result-body").TextContent);
        Assert.Equal("1 von 5 Fragen richtig, 4 diesmal nicht richtig", page.Find(".session-result-counts").TextContent);
        Assert.Equal("Photosynthese: von 50 % auf 42 %, weniger als vorher. Stand: im Aufbau", page.Find(".session-result-topic").TextContent);
        Assert.Equal(FeedbackTexts.SessionReport.GoalOpen, page.Find(".session-result-goal").TextContent);
        var next = page.Find(".session-result-next a.learn-now-button");
        Assert.Equal($"lernen/{NextBlockId:D}", next.GetAttribute("href"));
        Assert.StartsWith(FeedbackTexts.SessionReport.NextBlock, next.TextContent, StringComparison.Ordinal);
        Assert.Equal(" zu „Zellatmung“", next.QuerySelector(".visually-hidden")!.TextContent);
        Assert.Single(page.FindAll(".session-result-next a"));
        Assert.Empty(page.FindAll(".state-actions"));
        Assert.Equal(new ThreadShape(ThreadKind.Ring) { Percent = 42 }, page.FindComponent<ThreadScene>().Instance.Shape);
    }

    // AC: one click to the next step, without another block a new bonus review
    [Fact]
    public void LastBlock_LeadsIntoABonusReview()
    {
        var page = Render(Ok(Report() with { Next = null, DailyGoal = DailyGoalState.Reached }));

        var next = page.Find(".session-result-next a.learn-now-button");
        Assert.Equal($"lernen/bonus?nach={Session:D}", next.GetAttribute("href"));
        Assert.Equal(FeedbackTexts.Plan.StartBonus, next.TextContent);
        Assert.Equal(FeedbackTexts.Plan.GoalReached, page.Find(".session-result-goal").TextContent);
    }

    [Fact]
    public void BonusReview_SaysItCountsForNoGoal()
    {
        var page = Render(Ok(Report() with { Bonus = true, DailyGoal = DailyGoalState.Reached }));

        Assert.Equal(FeedbackTexts.SessionReport.BonusOutsideGoal, page.Find(".session-result-goal").TextContent);
    }

    [Fact]
    public void NoGoal_LeavesTheGoalOut()
    {
        var page = Render(Ok(Report() with { DailyGoal = DailyGoalState.None }));

        Assert.Empty(page.FindAll(".session-result-goal"));
    }

    // All right leaves the second part out, a rise and an unknown start are said in words too.
    [Theory]
    [InlineData(5, 50, 62, "5 von 5 Fragen richtig", "Photosynthese: von 50 % auf 62 %, mehr als vorher. Stand: im Aufbau")]
    [InlineData(4, 62, 62, "4 von 5 Fragen richtig, 1 diesmal nicht richtig", "Photosynthese: von 62 % auf 62 %, so viel wie vorher. Stand: im Aufbau")]
    [InlineData(3, null, 40, "3 von 5 Fragen richtig, 2 diesmal nicht richtig", "Photosynthese: jetzt 40 %. Stand: im Aufbau")]
    public void CountsAndChange_InWords(int correct, int? before, int after, string counts, string topic)
    {
        var page = Render(Ok(Report(correct, before, after)));

        Assert.Equal(counts, page.Find(".session-result-counts").TextContent);
        Assert.Equal(topic, page.Find(".session-result-topic").TextContent);
    }

    // #1317: users rate cards themselves, the hit rate leaves them out
    [Theory]
    [InlineData(1, "Du hast 1 Karte gelernt.")]
    [InlineData(4, "Du hast 4 Karten gelernt.")]
    public void Cards_HaveTheirOwnLine(int cards, string line)
    {
        var page = Render(Ok(Report(correct: 5) with { Cards = cards }));

        Assert.Equal("5 von 5 Fragen richtig", page.Find(".session-result-counts").TextContent);
        Assert.Equal(line, page.Find(".session-result-cards").TextContent);
        Assert.Equal(FeedbackTexts.For(SessionResult.AllRight).Title, page.Find(".session-result-title").TextContent);
    }

    [Fact]
    public void NoCards_SaysNothingAboutThem() =>
        Assert.Empty(Render(Ok(Report())).FindAll(".session-result-cards"));

    [Fact]
    public void OnlyCards_IsAResultWithoutQuestions()
    {
        var page = Render(Ok(WithoutAnswers(cards: 3)));

        Assert.Equal("Karten geschafft.", page.Find(".session-result-title").TextContent);
        Assert.Equal("Mit jeder Wiederholung bleiben sie länger im Kopf.", page.Find(".session-result-body").TextContent);
        Assert.Equal("Du hast 3 Karten gelernt.", page.Find(".session-result-cards").TextContent);
        Assert.Empty(page.FindAll(".session-result-counts"));
        Assert.Single(page.FindAll(".session-result-topic"));
        Assert.Single(page.FindAll(".session-result-next a"));
    }

    [Fact]
    public void CardsUnknown_SaysSo_AndTheRestIsThere()
    {
        var page = Render(Ok(Report() with { Cards = null }));

        Assert.Equal(FeedbackTexts.SessionReport.CardsUnknown, page.Find(".session-result-cards").TextContent);
        Assert.Equal("3 von 5 Fragen richtig, 2 diesmal nicht richtig", page.Find(".session-result-counts").TextContent);
        Assert.Single(page.FindAll(".session-result-topic"));
        Assert.Single(page.FindAll(".session-result-next a"));
        Assert.Empty(page.FindAll(".state-actions"));
    }

    // maybe there were only cards, claim nothing about the questions
    [Fact]
    public void CardsUnknownWithoutAnswers_KeepsThePlainTitle()
    {
        var page = Render(Ok(WithoutAnswers(cards: null)));

        Assert.Equal(FeedbackTexts.Runner.Completed, page.Find(".session-result-title").TextContent);
        Assert.Equal(FeedbackTexts.SessionReport.CardsUnknown, page.Find(".session-result-cards").TextContent);
        Assert.Empty(page.FindAll(".session-result-counts"));
    }

    [Fact]
    public void BrokenOffAfterCards_IsAPauseThatNamesThem()
    {
        var page = Render(Ok(WithoutAnswers(cards: 2) with { Completed = false }), aborted: true);

        Assert.Equal(FeedbackTexts.For(SessionResult.Cancelled).Title, page.Find(".session-result-title").TextContent);
        Assert.Equal("Du hast 2 Karten gelernt.", page.Find(".session-result-cards").TextContent);
        Assert.Empty(page.FindAll(".session-result-counts"));
    }

    // Without names from Knowledge the line is still there.
    [Fact]
    public void TopicsFailed_NamesItPlainly()
    {
        var page = Render(Ok(Report()), new FakeLearningMaterial().Topics(CallOutcome<IReadOnlyList<TopicInfo>>.Failed()));

        Assert.StartsWith($"{FeedbackTexts.Plan.UnnamedTopic}: ", page.Find(".session-result-topic").TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public void Aborted_IsAPause_FromTheStart()
    {
        var gate = new TaskCompletionSource();
        var page = Render(new FakeSessionResults { Gate = gate }.Round(Ok(Report())), aborted: true);

        Assert.Equal(FeedbackTexts.For(SessionResult.Cancelled).Title, page.Find(".session-result-title").TextContent);
        gate.SetResult();
    }

    [Fact]
    public void AllRight_SaysSo()
    {
        var page = Render(Ok(Report(correct: 5)));

        Assert.Equal("Stark, alles richtig.", page.Find(".session-result-title").TextContent);
    }

    // AC2 of #406: while waiting counts and next step show, the mastery never as a number
    [Fact]
    public void Waiting_ShowsCountsAndLoading_NoMastery()
    {
        var gate = new TaskCompletionSource();
        var results = new FakeSessionResults { Gate = gate }.Round(Ok(Report()), Report(complete: false));
        var page = Render(results);

        page.WaitForAssertion(() => Assert.Equal("3 von 5 Fragen richtig, 2 diesmal nicht richtig", page.Find(".session-result-counts").TextContent));
        Assert.Contains(FeedbackTexts.SessionReport.Evaluating, page.Find("[role=status]").TextContent);
        Assert.Empty(page.FindAll(".session-result-topic"));
        Assert.Single(page.FindAll(".session-result-next a"));

        gate.SetResult();
        page.WaitForAssertion(() => Assert.Single(page.FindAll(".session-result-topic")));
        Assert.Contains(FeedbackTexts.SessionReport.Ready, page.Find("[role=status]").TextContent);
    }

    // #1368: Flashcards is down, only the mastery is left open
    [Fact]
    public void WaitingAfterCards_ShowsTheRestAtOnce()
    {
        var gate = new TaskCompletionSource();
        var page = Render(new FakeSessionResults { Gate = gate }.Round(Ok(Report()), Report(complete: false) with { Cards = null }));

        page.WaitForAssertion(() => Assert.Equal(FeedbackTexts.SessionReport.CardsUnknown, page.Find(".session-result-cards").TextContent));
        Assert.Contains("Dein Lernstand wird berechnet …", page.Find("[role=status]").TextContent);
        Assert.Single(page.FindAll(".session-result-counts"));
        Assert.Single(page.FindAll(".session-result-goal"));
        Assert.Single(page.FindAll(".session-result-next a"));
        Assert.Empty(page.FindAll(".session-result-topic"));
        gate.SetResult();
    }

    // AC2 of #406: past the limit a plain hint and a button. Checking again waits anew.
    [Fact]
    public async Task PastTheLimit_HintAndCheckAgain()
    {
        var results = new FakeSessionResults().Round(Ok(Report(complete: false))).Round(Ok(Report()));
        var page = Render(results);

        page.WaitForAssertion(() => Assert.Contains(FeedbackTexts.SessionReport.Slow, page.Find(".session-result-slow").TextContent));
        Assert.Empty(page.FindAll(".session-result-topic"));

        await page.Find(".state-actions button").ClickAsync(new());

        page.WaitForAssertion(() => Assert.Single(page.FindAll(".session-result-topic")));
        Assert.Equal(2, results.Waits);
        Assert.Empty(page.FindAll(".session-result-slow"));
    }

    [Fact]
    public void TopicRemoved_SaysSo_WithoutMastery()
    {
        var page = Render(Ok(Report(complete: false) with { TopicRemoved = true }));

        Assert.Contains(FeedbackTexts.SessionReport.TopicRemoved, page.Find(".session-result-removed").TextContent);
        Assert.Empty(page.FindAll(".session-result-topic"));
        Assert.Single(page.FindAll(".session-result-next a"));
    }

    // Without the result the title stays plain and there is no next step to offer, only the retry.
    [Fact]
    public async Task Failure_ShowsTheConnectionProblem_AndRetries()
    {
        var results = new FakeSessionResults()
            .Round(CallOutcome<SessionReport>.Failed("4bf92f3577b34da6a3ce929d0e0e4736"))
            .Round(Ok(Report()));
        var page = Render(results);

        page.WaitForAssertion(() => Assert.Contains(FeedbackTexts.SessionReport.LoadFailed, page.Markup));
        Assert.Equal(FeedbackTexts.Runner.Completed, page.Find(".session-result-title").TextContent);
        Assert.Empty(page.FindAll(".session-result-counts"));
        Assert.Empty(page.FindAll(".session-result-next"));

        await page.Find(".state-actions button").ClickAsync(new());

        page.WaitForAssertion(() => Assert.Single(page.FindAll(".session-result-topic")));
    }

    // Thresholds of docs/ux-texts.md at their edges.
    [Theory]
    [InlineData(true, 5, 5, SessionResult.AllRight)]
    [InlineData(true, 1, 1, SessionResult.AllRight)]
    [InlineData(true, 10, 10, SessionResult.AllRight)]
    [InlineData(true, 10, 9, SessionResult.VeryGood)]
    [InlineData(true, 10, 8, SessionResult.Good)]
    [InlineData(true, 10, 7, SessionResult.Good)]
    [InlineData(true, 10, 6, SessionResult.Mixed)]
    [InlineData(true, 10, 4, SessionResult.Mixed)]
    [InlineData(true, 10, 3, SessionResult.ManyMistakes)]
    [InlineData(true, 3, 0, SessionResult.ManyMistakes)]
    [InlineData(true, 0, 0, SessionResult.NoQuestions)]
    [InlineData(true, 0, 0, SessionResult.OnlyCards, 1)]
    [InlineData(true, 10, 3, SessionResult.ManyMistakes, 50)]
    [InlineData(false, 0, 0, SessionResult.Cancelled, 5)]
    [InlineData(false, 10, 10, SessionResult.Cancelled)]
    public void StateOf_FollowsTheShareOfRightAnswers(bool completed, int answered, int correct, SessionResult expected, int cards = 0) =>
        Assert.Equal(expected, SessionResults.StateOf(
            Report() with { Completed = completed, Answered = answered, Correct = correct, Wrong = answered - correct, Cards = cards }));

    public static TheoryData<int, DailyGoalState, bool, bool> Cases()
    {
        var cases = new TheoryData<int, DailyGoalState, bool, bool>();
        foreach (var correct in new[] { 5, 4, 2, 0 })
        {
            foreach (var goal in Enum.GetValues<DailyGoalState>())
            {
                cases.Add(correct, goal, false, false);
                cases.Add(correct, goal, true, true);
            }
        }

        return cases;
    }

    // AC: the text rules hold in every state the closing screen can show
    [Theory]
    [MemberData(nameof(Cases))]
    public void EveryState_KeepsTheTextRules(int correct, DailyGoalState goal, bool bonus, bool aborted)
    {
        var page = Render(Ok(Report(correct, before: 60, after: 40) with { DailyGoal = goal, Bonus = bonus, Completed = !aborted }), aborted: aborted);

        Assert.Empty(FeedbackTextTests.Violations(string.Concat(page.Nodes.Select(node => node.TextContent))));
    }

    [Fact]
    public void WaitingSlowRemovedAndFailed_KeepTheTextRules()
    {
        foreach (var results in new[]
        {
            new FakeSessionResults().Round(Ok(Report(complete: false))),
            new FakeSessionResults().Round(Ok(Report(complete: false) with { TopicRemoved = true })),
            new FakeSessionResults().Round(Ok(WithoutAnswers(cards: 3))),
            new FakeSessionResults().Round(Ok(WithoutAnswers(cards: null))),
            new FakeSessionResults().Round(CallOutcome<SessionReport>.Failed()),
            new FakeSessionResults().Round(new CallOutcome<SessionReport>(CallResult.NotFound)),
        })
        {
            using var context = new BunitContext();
            context.Services.AddSingleton<ISessionResults>(results);
            context.Services.AddSingleton<ILearningMaterial>(Material());
            var page = context.Render<SessionResultView>(parameters => parameters.Add(p => p.SessionId, Session));

            Assert.Empty(FeedbackTextTests.Violations(string.Concat(page.Nodes.Select(node => node.TextContent))));
        }
    }

    private IRenderedComponent<SessionResultView> Render(FakeSessionResults results, FakeLearningMaterial? material = null, bool aborted = false)
    {
        JSInterop.AllowFocusRescue();
        Services.AddSingleton<ISessionResults>(results);
        Services.AddSingleton<ILearningMaterial>(material ?? Material());
        return Render<SessionResultView>(parameters => parameters.Add(p => p.SessionId, Session).Add(p => p.Aborted, aborted));
    }

    private IRenderedComponent<SessionResultView> Render(CallOutcome<SessionReport> outcome, FakeLearningMaterial? material = null, bool aborted = false) =>
        Render(new FakeSessionResults().Round(outcome), material, aborted);

    private static FakeLearningMaterial Material() =>
        new FakeLearningMaterial().Topics(new TopicInfo(Topic, "Photosynthese", []), new TopicInfo(NextTopic, "Zellatmung", []));

    private static CallOutcome<SessionReport> Ok(SessionReport report) => CallOutcome<SessionReport>.Ok(report);

    private static SessionReport WithoutAnswers(int? cards) => Report() with { Answered = 0, Correct = 0, Wrong = 0, Cards = cards };

    private static SessionReport Report(int correct = 3, int? before = 50, int after = 62, bool complete = true) => new(
        Session,
        Completed: true,
        Answered: 5,
        Correct: correct,
        Wrong: 5 - correct,
        Complete: complete,
        MasteryAvailable: true,
        Topics: complete ? [new MasteryChange(Topic, before is { } start ? new(start, "new") : null, new(after, "building"))] : null,
        DailyGoal: DailyGoalState.Open,
        Next: new NextBlock(NextBlockId, NextTopic, BlockKind.Learn, 15),
        TopicRemoved: false);
}