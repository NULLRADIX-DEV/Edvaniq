using Bunit;

using Edvaniq.Client.UI.Pages;

namespace Edvaniq.Client.UnitTests;

public sealed class AiMarkingTests : BunitContext
{
    [Fact]
    public void Page_NamesTheMarkTheViewsCarry()
    {
        var page = Render<AiMarking>();

        Assert.Equal(["data-ai-generated=\"true\"", "[data-ai-generated]"], page.FindAll("code").Select(code => code.TextContent));
        Assert.Equal("true", Assert.Single(AiMark.Always).Value);
    }

    [Fact]
    public void Page_SaysThereIsNoWatermark()
    {
        Assert.Contains("kopiertem Text", Render<AiMarking>().Markup);
        Assert.Contains("Ein unsichtbares Wasserzeichen im Text gibt es", Render<AiMarking>().Markup);
    }
}