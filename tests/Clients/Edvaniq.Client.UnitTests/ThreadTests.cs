using Bunit;

using Edvaniq.Client.Core;
using Edvaniq.Client.UI.Pages;
using Edvaniq.Client.UI.Shell;

using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Client.UnitTests;

public sealed class ThreadTests : BunitContext
{
    private static readonly ThreadShape Ring = new(ThreadKind.Ring) { Percent = 62 };

    private readonly ThreadBoard board = new();

    [Fact]
    public void Leave_OfTheOldPage_KeepsTheShapeOfTheNewOne()
    {
        object old = new(), next = new();
        board.Show(old, new ThreadShape(ThreadKind.Question));
        board.Show(next, Ring);

        board.Leave(old);
        Assert.Equal(Ring, board.Shape);

        board.Leave(next);
        Assert.Null(board.Shape);
    }

    // A question in a session draws over the session, and gives the place back.
    [Fact]
    public void LatestShape_Wins_AndGivesThePlaceBack()
    {
        object session = new(), question = new();
        board.Show(session, Ring);
        board.Show(question, new ThreadShape(ThreadKind.Question));
        board.Show(session, Ring with { Percent = 70 });
        Assert.Equal(ThreadKind.Question, board.Shape?.Kind);

        board.Show(question, null);
        Assert.Equal(70, board.Shape?.Percent);

        board.Leave(question);
        Assert.Equal(70, board.Shape?.Percent);
    }

    [Fact]
    public void Show_TellsOnlyAboutANewShape()
    {
        var changes = 0;
        board.Changed += () => changes++;

        board.Show(this, new ThreadShape(ThreadKind.Path) { Steps = [ThreadStep.Done, ThreadStep.Next] });
        board.Show(this, new ThreadShape(ThreadKind.Path) { Steps = [ThreadStep.Done, ThreadStep.Next] });
        Assert.Equal(1, changes);

        board.Show(this, new ThreadShape(ThreadKind.Path) { Steps = [ThreadStep.Done, ThreadStep.Done] });
        Assert.Equal(2, changes);
    }

    [Fact]
    public void Stage_LoadsTheScript_OnlyWithAShape()
    {
        var module = JSInterop.SetupModule(ThreadStage.Module);
        module.Mode = JSRuntimeMode.Loose;
        var drawing = module.SetupModule("attach", _ => true);
        drawing.Mode = JSRuntimeMode.Loose;
        var stage = Render<ThreadStage>(parameters => parameters.Add(thread => thread.Board, board));

        Assert.Equal("true", stage.Find(".thread").GetAttribute("aria-hidden"));
        Assert.Empty(stage.FindAll(".thread-shown"));
        Assert.Empty(JSInterop.Invocations["import"]);

        board.Show(this, Ring);

        stage.WaitForAssertion(() => Assert.Single(drawing.Invocations["show"]));
        Assert.Single(stage.FindAll(".thread-shown"));
        var sent = drawing.Invocations["show"].Single().Arguments;
        Assert.Equal("ring", sent[0]);
        Assert.Equal(62, sent[2]);
    }

    [Fact]
    public void Stage_SendsACurve_WithItsPlaceAndColor()
    {
        var module = JSInterop.SetupModule(ThreadStage.Module);
        var drawing = module.SetupModule("attach", _ => true);
        drawing.Mode = JSRuntimeMode.Loose;
        var stage = Render<ThreadStage>(parameters => parameters.Add(thread => thread.Board, board));

        board.Show(this, new ThreadShape(ThreadKind.Curve) { Values = [62, 85], Current = 1, Tone = ThreadTone.Sage });

        stage.WaitForAssertion(() => Assert.Single(drawing.Invocations["show"]));
        Assert.Single(stage.FindAll(".thread-small"));
        var sent = drawing.Invocations["show"].Single().Arguments;
        Assert.Equal("curve", sent[0]);
        Assert.Equal([62, 85], Assert.IsAssignableFrom<IEnumerable<int>>(sent[4]));
        Assert.Equal(1, sent[5]);
        Assert.Equal("sage", sent[6]);
    }

    [Fact]
    public void Topics_ShowTheirMastery_AndTheDotFollowsTheRow()
    {
        TopicInfo search = new(Guid.NewGuid(), "Suchen", [new(Guid.NewGuid(), "Lineare Suche"), new(Guid.NewGuid(), "Binäre Suche")]);
        TopicInfo sorting = new(Guid.NewGuid(), "Bubblesort", []);
        var progress = new FakeLearningProgress().Answer(
            new TopicProgress(search.Subtopics[0].Id, 30, TopicState.Weakness, null),
            new TopicProgress(search.Subtopics[1].Id, 85, TopicState.Secure, null),
            new TopicProgress(sorting.Id, 50, TopicState.New, null));
        Services.AddSingleton<ILearningProgress>(progress);
        Services.AddSingleton(new AnswerSync(progress));
        Services.AddSingleton<IReturnSignal>(new FakeReturnSignal());

        var rows = Render<TopicRows>(parameters => parameters
            .AddCascadingValue(board).Add(list => list.Topics, [search, sorting]).Add(list => list.Drawn, true));

        Assert.Equal(["Dein Lernstand: 30 %", "Dein Lernstand: 85 %", "Dein Lernstand: neu"],
            rows.FindAll(".topic-row-value").Select(value => value.TextContent.Trim()));
        // the topic above the two has no mastery of its own, and a new one starts at the bottom
        Assert.Equal([30, 85, 0], board.Shape!.Values);
        Assert.Equal((0, ThreadTone.Ocher), (board.Shape.Current, board.Shape.Tone));

        rows.FindAll(".topic-row")[2].TriggerEvent("onmouseenter", new Microsoft.AspNetCore.Components.Web.MouseEventArgs());
        Assert.Equal((1, ThreadTone.Sage), (board.Shape.Current, board.Shape.Tone));

        rows.FindAll(".topic-row")[3].FocusIn();
        Assert.Equal((2, ThreadTone.Sky), (board.Shape.Current, board.Shape.Tone));
    }

    [Fact]
    public void SystemStatus_DrawsWhatThePingFound()
    {
        Services.AddSingleton<IPing>(new FakePing(PingOutcome.Failed("trace"), new PingOutcome(new PingResult(42, DateTimeOffset.UnixEpoch))));

        var check = Render<PingCheck>(parameters => parameters.AddCascadingValue(board));
        Assert.Equal(ThreadKind.Wrong, board.Shape?.Kind);

        check.Find("button").Click();
        Assert.Equal(ThreadKind.Right, board.Shape?.Kind);
    }

    [Fact]
    public void TodayPlan_DrawsItsBlocks()
    {
        Guid first = Guid.NewGuid(), second = Guid.NewGuid(), third = Guid.NewGuid();
        var plan = new TodayPlan(
            new DateOnly(2026, 12, 25),
            [
                new PlanBlock(Guid.NewGuid(), 15, BlockKind.Learn, Done: true, Id: first),
                new PlanBlock(Guid.NewGuid(), 5, BlockKind.Review, Id: second),
                new PlanBlock(Guid.NewGuid(), 10, BlockKind.Learn, Id: third),
            ],
            null,
            true,
            [],
            [],
            DailyGoal.Open,
            second);
        Services.AddSingleton<ITodayPlan>(new FakeTodayPlan().Answer(plan));
        Services.AddSingleton<ILearningMaterial>(new FakeLearningMaterial().Topics());
        Services.AddSingleton<ILearningGoals>(FakeLearningGoals.WithOne());
        Services.AddSingleton<IReturnSignal>(new FakeReturnSignal());
        Services.AddQuietAnswerSync();

        Render<CascadingValue<ThreadBoard>>(parameters => parameters
            .Add(value => value.Value, board)
            .AddChildContent<TodayPlanView>());

        Assert.Equal(new ThreadShape(ThreadKind.Path) { Steps = [ThreadStep.Done, ThreadStep.Next, ThreadStep.Open] }, board.Shape);
    }
}
