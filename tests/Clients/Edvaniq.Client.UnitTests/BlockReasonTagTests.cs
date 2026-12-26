using Bunit;

using Edvaniq.Client.Core;
using Edvaniq.Client.UI.Pages;

namespace Edvaniq.Client.UnitTests;

// #529: the words for each reason, and the kind where there is none
public sealed class BlockReasonTagTests : BunitContext
{
    [Theory]
    [InlineData(BlockReasonKind.Due, null, false, "Wiederholung fällig")]
    [InlineData(BlockReasonKind.Weakness, null, false, "Braucht noch Übung")]
    [InlineData(BlockReasonKind.New, null, false, "Neues Thema")]
    [InlineData(BlockReasonKind.Continue, null, false, "Angefangenes Thema")]
    [InlineData(BlockReasonKind.Exam, 7, false, "Prüfung in 7 Tagen")]
    [InlineData(BlockReasonKind.Exam, 2, false, "Prüfung in 2 Tagen")]
    [InlineData(BlockReasonKind.Exam, 1, false, "Prüfung morgen")]
    [InlineData(BlockReasonKind.Due, null, true, "Wiederholung fällig")]
    [InlineData(BlockReasonKind.Exam, 3, true, "3 Tage vor der Prüfung")]
    [InlineData(BlockReasonKind.Exam, 1, true, "Am Tag vor der Prüfung")]
    public void Reason_StandsInPlaceOfTheKind(BlockReasonKind kind, int? days, bool later, string expected)
    {
        var tag = RenderTag(Block with { Reason = new BlockReason(kind, days) }, later);

        var reason = tag.Find(".block-reason");
        Assert.Equal("Grund: ", reason.QuerySelector(".visually-hidden")!.TextContent);
        Assert.Equal($"Grund: {expected}", reason.TextContent);
        Assert.Empty(tag.FindAll(".block-kind"));
    }

    // Nobody hears "Grund:" without one
    [Theory]
    [InlineData(BlockKind.Learn, "Lernen")]
    [InlineData(BlockKind.Review, "Wiederholen")]
    public void WithoutAReason_OnlyTheKindShows(BlockKind kind, string expected)
    {
        var tag = RenderTag(Block with { Kind = kind });

        Assert.Equal(expected, tag.Find(".block-kind").TextContent);
        Assert.Empty(tag.FindAll(".block-reason, .visually-hidden"));
    }

    // Planning decides whether a done block still has one
    [Fact]
    public void DoneBlock_ShowsItsReason_OrItsKindWithoutOne()
    {
        var done = Block with { Done = true };

        var with = RenderTag(done with { Reason = new BlockReason(BlockReasonKind.New) });
        var without = RenderTag(done);

        Assert.Equal("Grund: Neues Thema", with.Find(".block-reason").TextContent);
        Assert.Empty(with.FindAll(".block-kind"));
        Assert.Equal("Lernen", without.Find(".block-kind").TextContent);
        Assert.Empty(without.FindAll(".block-reason"));
    }

    [Fact]
    public void ExamWithoutDays_ShowsTheKind()
    {
        var tag = RenderTag(Block with { Reason = new BlockReason(BlockReasonKind.Exam) });

        Assert.Equal("Lernen", tag.Find(".block-kind").TextContent);
    }

    private static readonly PlanBlock Block = new(Guid.NewGuid(), 20, BlockKind.Learn);

    private IRenderedComponent<BlockReasonTag> RenderTag(PlanBlock block, bool later = false) =>
        Render<BlockReasonTag>(parameters => parameters.Add(tag => tag.Block, block).Add(tag => tag.Later, later));
}