using Microsoft.Playwright;

namespace Edvaniq.Web.AccessibilityTests;

// #353: code in a summary shows in colors under the CSP, scrolls on its own and runs nothing
public sealed class CodeBlockPageTests(WebShell shell)
{
    private const int NarrowWidth = 320;

    private const string Text = """
        Die binäre Suche halbiert den Suchbereich.

        ```python
        def binaere_suche(liste, wert):
            links, rechts = 0, len(liste) - 1  # die Grenzen des Suchbereichs, beide gehören dazu
            print("<script>window.__xss = 1</script>")
        ```

        In JavaScript:

        ```js
        window.__xss = 2; alert("nie"); // <img src=x onerror="window.__xss = 3">
        ```
        """;

    [Theory]
    [InlineData(NarrowWidth)]
    [InlineData(WebShell.DesktopWidth)]
    public async Task Code_ShowsInColors_ScrollsByKeyboard_AndRunsNothing(int width)
    {
        var watch = new PlainText.Watch();
        await using var page = await OpenAsync(watch, width);
        var blocks = page.Page.Locator(".summary-text pre");
        await Assertions.Expect(blocks).ToHaveCountAsync(2);
        await Assertions.Expect(blocks.First).ToContainTextAsync("<script>window.__xss = 1</script>");

        var plain = await ColorAsync(blocks.First.Locator("code"));
        foreach (var kind in new[] { "keyword", "text", "comment", "number" })
        {
            Assert.NotEqual(plain, await ColorAsync(blocks.First.Locator($".code-{kind}").First));
        }

        // before axe, its own inline styles break the CSP
        await PlainText.AssertNothingRanAsync(page, watch, "main");
        await AxeScan.AssertNoViolationsAsync(page.Page, $"a summary with two code blocks at {width} px");
        Assert.True(await page.Page.EvaluateAsync<int>("() => document.documentElement.scrollWidth - document.documentElement.clientWidth") <= 0);

        await FocusByKeyboardAsync(page.Page, blocks.First);
        Assert.Equal("solid", await blocks.First.EvaluateAsync<string>("block => getComputedStyle(block).outlineStyle"));
        Assert.True(await blocks.First.EvaluateAsync<double>("block => parseFloat(getComputedStyle(block).outlineWidth)") >= 2);
        if (width == NarrowWidth)
        {
            await page.Page.Keyboard.PressAsync("ArrowRight");
            await page.Page.WaitForFunctionAsync("() => document.activeElement.scrollLeft > 0");
            Assert.Equal(0, await page.Page.EvaluateAsync<int>("() => Math.round(window.scrollX)"));
        }
    }

    // the user's own colors win, every piece looks like the code around it
    [Fact]
    public async Task ForcedColors_AreLeftAlone()
    {
        await using var page = await OpenAsync(new PlainText.Watch(), WebShell.DesktopWidth);
        await page.Page.EmulateMediaAsync(new PageEmulateMediaOptions { ForcedColors = ForcedColors.Active });
        var block = page.Page.Locator(".summary-text pre").First;

        Assert.Equal(await ColorAsync(block.Locator("code")), await ColorAsync(block.Locator(".code-keyword").First));
    }

    private Task<ShellPage> OpenAsync(PlainText.Watch watch, int width) =>
        shell.OpenSignedInAsync($"/themen/{Material.TopicId}/zusammenfassung", width, prepare: async browser =>
        {
            watch.On(browser);
            await Material.AnswerAsync(browser, documents: [new[] { Material.Document("Ready") }], topics: [Material.Topics]);
            await browser.RouteAsync("**/api/content/topics/*/summaries/standard", route => PlainText.FulfillAsync(route, new
            {
                topicId = Material.TopicId,
                length = "standard",
                status = "ready",
                text = Text.ReplaceLineEndings("\n"),
                failureCode = (string?)null,
                aiGenerated = true,
                createdAt = new DateTime(2026, 12, 22, 9, 0, 0, DateTimeKind.Utc),
                sources = Array.Empty<object>(),
            }));
        }, reloading: watch.Reset);

    private static Task<string> ColorAsync(ILocator element) => element.EvaluateAsync<string>("element => getComputedStyle(element).color");

    private static async Task FocusByKeyboardAsync(IPage page, ILocator target)
    {
        for (var i = 0; i < 40; i++)
        {
            if (await target.EvaluateAsync<bool>("element => element === document.activeElement"))
            {
                return;
            }

            await page.Keyboard.PressAsync("Tab");
        }

        Assert.Fail("Tab never reached the code.");
    }
}