using Bunit;

using Edvaniq.Client.UI.Pages;

namespace Edvaniq.Client.UnitTests;

public sealed class AiMarkingTests : BunitContext
{
    [Fact]
    public void Page_NamesTheMarkTheViewsCarry()
    {
        var page = Render<AiMarking>();

        Assert.Equal(["data-ai-generated=\"true\"", "[data-ai-generated]", "aiGenerated", "true", "aiGeneratedFields"], page.FindAll("code").Select(code => code.TextContent));
        Assert.Equal("true", Assert.Single(AiMark.Always).Value);
    }

    // The footer has no room for it on a phone
    [Fact]
    public void PublicPages_LeadThere()
    {
        Assert.Single(Render<Privacy>().FindAll("a[href=ki-kennzeichnung]"));
        Assert.Single(Render<OpenSource>().FindAll("a[href=ki-kennzeichnung]"));
    }

    // #1419: the texts are on a page now
    [Fact]
    public void Page_NamesLearningTexts()
    {
        var markup = Render<AiMarking>().Markup;

        Assert.Contains("Zusammenfassungen und Lerntexte schreibt in Edvaniq eine KI", markup);
        Assert.DoesNotContain("zeigt Edvaniq sie", markup);
    }

    [Fact]
    public void Page_SaysThereIsNoWatermark()
    {
        Assert.Contains("kopiertem Text", Render<AiMarking>().Markup);
        Assert.Contains("Ein unsichtbares Wasserzeichen im Text gibt es", Render<AiMarking>().Markup);
    }
}