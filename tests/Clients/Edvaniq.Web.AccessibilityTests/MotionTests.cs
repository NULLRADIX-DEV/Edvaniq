using Microsoft.Playwright;

namespace Edvaniq.Web.AccessibilityTests;

// Dropdown, menu and page change move, and end where they would without motion.
public sealed class MotionTests(WebShell shell)
{
    // Remembers every animation on the content, they are over long before a test could look.
    private const string Record = """
        () => {
            const animate = Element.prototype.animate;
            window.revealed = [];
            Element.prototype.animate = function (...args) {
                window.revealed.push(this.tagName);
                return animate.apply(this, args);
            };
        }
        """;

    [Fact]
    public async Task PageChange_RevealsTheNewPage_AndKeepsTheFocusOnItsHeading()
    {
        await using var page = await OpenMovingAsync("/bausteine", WebShell.DesktopWidth);
        await page.Page.EvaluateAsync(Record);

        await OpenPrivacyAsync(page.Page);

        await Assertions.Expect(page.Page.Locator("main h1")).ToBeFocusedAsync();
        Assert.Contains("H1", await page.Page.EvaluateAsync<string[]>("() => window.revealed"));
        await page.Page.WaitForFunctionAsync("() => document.querySelector('main').getAnimations({ subtree: true }).length === 0");
        await AxeScan.AssertNoViolationsAsync(page.Page, "/datenschutz after a page change");
    }

    [Fact]
    public async Task PageChange_StandsStill_WithReducedMotion()
    {
        await using var page = await shell.OpenAsync(shell.Address, "/bausteine", WebShell.DesktopWidth);
        await page.Page.EvaluateAsync(Record);

        await OpenPrivacyAsync(page.Page);

        Assert.Empty(await page.Page.EvaluateAsync<string[]>("() => window.revealed"));
    }

    [Fact]
    public async Task Menu_OpensAndCloses_AndHidesItsLinks()
    {
        await using var page = await OpenMovingAsync("/bausteine", WebShell.PhoneWidth);
        var button = page.Page.Locator(".shell-menu-button");
        var link = page.Page.Locator("#shell-nav a[href=systemstatus]");
        await Assertions.Expect(link).ToBeHiddenAsync();

        await button.ClickAsync();
        await Assertions.Expect(link).ToBeInViewportAsync();
        await page.Page.WaitForFunctionAsync("() => document.querySelector('#shell-nav').getAnimations({ subtree: true }).length === 0");
        await AxeScan.AssertNoViolationsAsync(page.Page, "the open menu");

        await button.ClickAsync();
        await Assertions.Expect(link).ToBeHiddenAsync();
        Assert.True(await page.Page.Locator("#shell-nav").EvaluateAsync<double>("nav => nav.getBoundingClientRect().height") <= 1);
    }

    [Theory]
    [InlineData(WebShell.PhoneWidth)]
    [InlineData(WebShell.DesktopWidth)]
    public async Task Dropdown_WorksByKeyboard_AndIsAccessibleWhileOpen(int width)
    {
        await using var page = await shell.OpenAsync(shell.Address, "/bausteine", width);
        var select = page.Page.Locator("#sample-shape");
        await select.FocusAsync();

        await page.Page.Keyboard.PressAsync("Space");
        await page.Page.WaitForFunctionAsync("() => document.querySelector('#sample-shape').matches(':open')");
        await AxeScan.AssertNoViolationsAsync(page.Page, $"the open dropdown at {width} px");

        await page.Page.Keyboard.PressAsync("ArrowDown");
        await page.Page.Keyboard.PressAsync("Enter");

        await Assertions.Expect(select).ToHaveValueAsync("question");
        await Assertions.Expect(select).ToBeFocusedAsync();
        Assert.False(await select.EvaluateAsync<bool>("element => element.matches(':open')"));
    }

    private static async Task OpenPrivacyAsync(IPage page)
    {
        await page.Locator(".shell-footer").GetByRole(AriaRole.Link, new LocatorGetByRoleOptions { Name = "Datenschutz" }).ClickAsync();
        await Assertions.Expect(page.Locator("main h1")).ToContainTextAsync("Datenschutz");
    }

    private async Task<ShellPage> OpenMovingAsync(string path, int width)
    {
        var page = await shell.OpenAsync(shell.Address, path, width);
        await page.Page.EmulateMediaAsync(new PageEmulateMediaOptions { ReducedMotion = ReducedMotion.NoPreference });
        return page;
    }
}
