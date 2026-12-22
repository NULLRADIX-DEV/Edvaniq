using Microsoft.Playwright;

namespace Edvaniq.Web.AccessibilityTests;

// #494: what a visitor without an account gets on "/"
public sealed class StartPageTests(WebShell shell)
{
    private const string Heading = "Lernen mit deinem eigenen Material";
    private const int Narrow = 320;

    // Every heading the main part shows while the page loads, "-" while there is none.
    private const string RecordHeadings = """
        window.headings = [];
        const look = () => {
            const main = document.querySelector("main");
            if (main) {
                const heading = main.querySelector("h1")?.textContent ?? "-";
                if (window.headings.at(-1) !== heading) window.headings.push(heading);
            }
        };
        new MutationObserver(look).observe(document, { childList: true, subtree: true, characterData: true });
        """;

    [Theory]
    [InlineData(WebShell.PhoneWidth)]
    [InlineData(WebShell.DesktopWidth)]
    public async Task Visitor_SeesBenefitAndAccess(int width)
    {
        await using var page = await shell.OpenAsync(shell.Address, "/", width);

        await Assertions.Expect(page.Page.Locator("h1")).ToHaveTextAsync(Heading);
        await Assertions.Expect(page.Page).ToHaveTitleAsync($"{Heading} – Edvaniq");
        await Assertions.Expect(page.Page.Locator(".start-steps li")).ToHaveCountAsync(4);
        await Assertions.Expect(page.Page.GetByText("brauchst du einen Einladungscode")).ToBeVisibleAsync();
        foreach (var link in await page.Page.Locator(".start-access a").AllAsync())
        {
            var box = await link.BoundingBoxAsync();
            Assert.True(box is { Height: >= 44, Width: >= 44 }, $"A target is {box!.Width} x {box.Height} px.");
        }

        Assert.Empty(page.PolicyViolations);
        await ReflowTests.AssertFitsAsync(page.Page, $"the start page at {width} px");
        await AxeScan.AssertNoViolationsAsync(page.Page, $"the start page at {width} px");
    }

    [Fact]
    public async Task LargeText_FitsTheNarrowestScreen()
    {
        await using var page = await shell.OpenAsync(shell.Address, "/", Narrow);
        await page.Page.EvaluateAsync("() => { document.documentElement.style.fontSize = '200%'; }");

        await ReflowTests.AssertFitsAsync(page.Page, $"the start page at {Narrow} px with large text");
        await AxeScan.AssertNoViolationsAsync(page.Page, $"the start page at {Narrow} px with large text");
    }

    [Fact]
    public async Task ForcedColors_KeepTheShapeOfBothButtons()
    {
        await using var page = await shell.OpenAsync(shell.Address, "/", WebShell.PhoneWidth);
        await page.Page.EmulateMediaAsync(new PageEmulateMediaOptions { ForcedColors = ForcedColors.Active });

        foreach (var link in await page.Page.Locator(".start-access a").AllAsync())
        {
            Assert.True(await link.EvaluateAsync<bool>(
                """
                element => {
                    const style = getComputedStyle(element);
                    return parseFloat(style.borderTopWidth) >= 2 && style.borderTopColor !== style.backgroundColor;
                }
                """));
        }

        await AxeScan.AssertNoViolationsAsync(page.Page, "the start page in forced colors");
    }

    [Theory]
    [InlineData("Registrieren", "/registrieren")]
    [InlineData("Anmelden", "/login")]
    public async Task Keyboard_LeadsIn(string link, string path)
    {
        await using var page = await shell.OpenAsync(shell.Address, "/", WebShell.PhoneWidth);
        var target = page.Page.Locator(".start-access").GetByRole(AriaRole.Link, new LocatorGetByRoleOptions { Name = link });

        for (var press = 0; press < 20 && !await target.EvaluateAsync<bool>("element => element === document.activeElement"); press++)
        {
            await page.Page.Keyboard.PressAsync("Tab");
        }

        await Assertions.Expect(target).ToBeFocusedAsync();
        await page.Page.Keyboard.PressAsync("Enter");

        await Assertions.Expect(page.Page).ToHaveURLAsync(shell.Address + path);
        await Assertions.Expect(page.Page.Locator("h1")).ToHaveTextAsync(link);
        await Assertions.Expect(page.Page.Locator("h1")).ToBeFocusedAsync();
    }

    [Theory]
    [InlineData("Registrieren", "/registrieren")]
    [InlineData("Anmelden", "/login")]
    public async Task WithoutScript_TheLinksLeadIn(string link, string path)
    {
        var page = await shell.OpenWithoutScriptAsync("/", WebShell.PhoneWidth);
        await using var context = page.Context;

        await Assertions.Expect(page.Locator("h1")).ToHaveTextAsync(Heading);
        await Assertions.Expect(page.GetByText("brauchst du einen Einladungscode")).ToBeVisibleAsync();
        await page.Locator(".start-access").GetByRole(AriaRole.Link, new LocatorGetByRoleOptions { Name = link }).ClickAsync();

        await Assertions.Expect(page).ToHaveURLAsync(shell.Address + path);
        await Assertions.Expect(page.Locator("h1")).ToHaveTextAsync(link);
    }

    [Fact]
    public async Task Visitor_SeesNoFlicker_WhileTheAppStarts()
    {
        await using var page = await shell.OpenAsync(shell.Address, "/datenschutz", WebShell.PhoneWidth);
        await page.Page.AddInitScriptAsync(RecordHeadings);

        await page.LoadAsync(shell.Address + "/");

        Assert.Equal([Heading], await page.Page.EvaluateAsync<string[]>("() => window.headings"));
    }

    [Fact]
    public async Task SignedIn_NeverSeesTheStartPage_WhileTheAppStarts()
    {
        await using var page = await shell.OpenSignedInAsync("/", WebShell.PhoneWidth, prepare: async browser =>
        {
            await Material.AnswerPlanAsync(browser, Material.Plan());
            await browser.AddInitScriptAsync(RecordHeadings);
        });

        var headings = await page.Page.EvaluateAsync<string[]>("() => window.headings");
        Assert.Contains("Start", headings);
        Assert.DoesNotContain(Heading, headings);
    }
}