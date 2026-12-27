using Microsoft.Playwright;

namespace Edvaniq.Web.AccessibilityTests;

// #529: why each block is in the plan, on Home and on the page with the week
public sealed class BlockReasonPageTests(WebShell shell)
{
    private const int SmallestPhone = 320;

    [Theory]
    [InlineData(SmallestPhone)]
    [InlineData(WebShell.PhoneWidth)]
    [InlineData(WebShell.DesktopWidth)]
    public async Task Home_NamesTheReasonOfEachBlock(int width)
    {
        await using var page = await OpenHomeAsync(width);
        await Assertions.Expect(page.Page.Locator(".block-reason")).ToHaveTextAsync(
            ["Grund: Wiederholung fällig", "Grund: Neues Thema", "Grund: Braucht noch Übung"]);

        await CheckAsync(page.Page, $"Home with reasons at {width} px");
    }

    [Theory]
    [InlineData(SmallestPhone)]
    [InlineData(WebShell.PhoneWidth)]
    [InlineData(WebShell.DesktopWidth)]
    public async Task Week_CountsTheExamFromEachDay(int width)
    {
        await using var page = await OpenWeekAsync(width);
        await page.Page.Locator(".week-day").Nth(2).GetByRole(AriaRole.Button).PressAsync("Enter");
        await Assertions.Expect(page.Page.Locator(".block-reason:visible")).ToHaveTextAsync(
            ["Grund: Wiederholung fällig", "Grund: Prüfung in 3 Tagen", "Grund: Am Tag vor der Prüfung"]);

        await CheckAsync(page.Page, $"the week with reasons at {width} px");
    }

    // Two short lines per block, otherwise the week no longer fits on the screen
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OnAPhone_TheReasonSharesItsLineWithTheMinutes(bool home)
    {
        await using var page = await (home ? OpenHomeAsync(WebShell.PhoneWidth) : OpenWeekAsync(WebShell.PhoneWidth));
        if (!home)
        {
            await page.Page.Locator(".week-day").Nth(2).GetByRole(AriaRole.Button).PressAsync("Enter");
        }

        var reasons = page.Page.Locator(".block-reason:visible");
        var minutes = page.Page.Locator(".plan-minutes:visible, .week-minutes:visible");
        await Assertions.Expect(reasons).ToHaveCountAsync(3);
        await Assertions.Expect(minutes).ToHaveCountAsync(3);

        for (var block = 0; block < 3; block++)
        {
            var reason = (await reasons.Nth(block).BoundingBoxAsync())!;
            var time = (await minutes.Nth(block).BoundingBoxAsync())!;
            Assert.Equal(time.Y + (time.Height / 2), reason.Y + (reason.Height / 2), 2.0);
            Assert.True(reason.X + reason.Width <= time.X, $"Block {block}: the reason ends at {reason.X + reason.Width}, the minutes start at {time.X}.");
        }
    }

    // Both plans have a topic whose name is one long word
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LongNames_StayInside_WithLargeText(bool home)
    {
        await using var page = await (home ? OpenHomeAsync(SmallestPhone) : OpenWeekAsync(SmallestPhone));
        await Assertions.Expect(page.Page.Locator("main")).ToContainTextAsync(Material.LongWord);

        await page.Page.EvaluateAsync("() => { document.documentElement.style.fontSize = '200%'; }");

        await Assertions.Expect(page.Page.Locator(".block-reason").First).ToBeVisibleAsync();
        await ReflowTests.AssertFitsAsync(page.Page, $"{(home ? "Home" : "the week")} with reasons and large text");

        // Words on top of each other are not cut off, lines below each other touch by a pixel
        var covered = await page.Page.EvaluateAsync<string[]>(
            """
            () => [...document.querySelectorAll('.plan-block, .week-block')].filter(block => {
                const box = part => {
                    const range = document.createRange();
                    range.selectNodeContents(block.querySelector(part));
                    return range.getBoundingClientRect();
                };
                const reason = box('.block-reason'), minutes = box('.plan-minutes, .week-minutes');
                return minutes.width > 0 && reason.left < minutes.right && minutes.left < reason.right && reason.top < minutes.bottom - 4 && minutes.top < reason.bottom - 4;
            }).map(block => block.textContent)
            """);
        Assert.Empty(covered);
    }

    private Task<ShellPage> OpenHomeAsync(int width) =>
        shell.OpenSignedInAsync("/", width, prepare: browser => Material.AnswerPlanAsync(browser, Material.Plan()));

    private Task<ShellPage> OpenWeekAsync(int width) =>
        shell.OpenSignedInAsync("/plan", width, prepare: browser => Material.AnswerWeekAsync(browser, Material.Week()));

    private static async Task CheckAsync(IPage page, string where)
    {
        await ReflowTests.AssertFitsAsync(page, where);
        await AxeScan.AssertNoViolationsAsync(page, where);
    }
}