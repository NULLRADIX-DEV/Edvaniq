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
