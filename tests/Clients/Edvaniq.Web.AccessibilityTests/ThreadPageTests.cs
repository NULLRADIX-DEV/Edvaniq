using Microsoft.Playwright;

namespace Edvaniq.Web.AccessibilityTests;

// The drawing follows the page, comes to rest, and stands still with reduced motion.
public sealed class ThreadPageTests(WebShell shell)
{
    private const string Canvas = ".thread canvas";

    // How many pixels are painted, and a sum that changes with any of them.
    private const string Painted = """
        canvas => {
            const data = canvas.getContext("2d").getImageData(0, 0, canvas.width, canvas.height).data;
            let count = 0, sum = 0;
            for (let i = 0; i < data.length; i += 4) {
                count += data[i + 3] > 0 ? 1 : 0;
                sum = (sum * 31 + data[i] + data[i + 1] * 7 + data[i + 2] * 13 + data[i + 3]) % 1000000007;
            }

            return [count, sum];
        }
        """;

    [Theory]
    [InlineData(WebShell.PhoneWidth)]
    [InlineData(WebShell.DesktopWidth)]
    public async Task Home_DrawsTheDay_AndKeepsThePageAccessible(int width)
    {
        await using var page = await shell.OpenSignedInAsync("/", width, prepare: browser =>
            Material.AnswerPlanAsync(browser, Material.Plan(done: 1)));
        await Assertions.Expect(page.Page.Locator(".plan-block")).ToHaveCountAsync(3);

        await RestAsync(page.Page);

        Assert.True((await PaintedAsync(page.Page))[0] > 1000);
        Assert.True(await page.Page.EvaluateAsync<int>("() => document.documentElement.scrollWidth - document.documentElement.clientWidth") <= 0);
        Assert.False(await page.Page.EvaluateAsync<bool>("""
            () => {
                const [text, drawing] = ["#main", ".thread"].map(name => document.querySelector(name).getBoundingClientRect());
                return text.left < drawing.right && drawing.left < text.right && text.top < drawing.bottom && drawing.top < text.bottom;
            }
            """), "The drawing covers the text.");
        await AxeScan.AssertNoViolationsAsync(page.Page, $"/ with the thread at {width} px");
    }

    // Every place the heading had from the first paint on
    private const string Watch = """
        window.tops = [];
        const look = () => {
            const heading = document.querySelector("main h1");
            const top = heading && scrollY === 0 ? Math.round(heading.getBoundingClientRect().top) : null;
            if (top !== null && window.tops.at(-1) !== top) {
                window.tops.push(top);
            }

            requestAnimationFrame(look);
        };
        requestAnimationFrame(look);
        """;

    [Theory]
    [InlineData("/")]
    [InlineData("/plan")]
    [InlineData("/themen")]
    [InlineData("/themen/verzeichnis")]
    [InlineData("/karten")]
    [InlineData("/lernziele")]
    [InlineData("/lernziele/neu")]
    [InlineData("/einstellungen")]
    [InlineData("/systemstatus")]
    public async Task Heading_StaysInPlace_WhileThePageLoads(string path)
    {
        await using var page = await shell.OpenSignedInAsync(path, WebShell.PhoneWidth, prepare: async browser =>
        {
            await Material.AnswerPlanAsync(browser, Material.Plan());
            await TopicDirectoryPageTests.AnswerAsync(browser);
            await browser.AddInitScriptAsync(Watch);
        });
        await Assertions.Expect(page.Page.Locator("main .loading")).ToHaveCountAsync(0);
        await RestAsync(page.Page);

        Assert.Single(await page.Page.EvaluateAsync<int[]>("() => window.tops"));
    }

    // WCAG 2.2.2: nothing moves on its own for more than five seconds.
    [Fact]
    public async Task Thread_ComesToRest_AndMovesAgainForANewShape()
    {
        await using var page = await shell.OpenAsync(shell.Address, "/bausteine", WebShell.DesktopWidth);
        await page.Page.EmulateMediaAsync(new PageEmulateMediaOptions { ReducedMotion = ReducedMotion.NoPreference });
        await Assertions.Expect(page.Page.Locator(Canvas)).ToHaveAttributeAsync("data-moving", "true");
        await RestAsync(page.Page);
        var resting = await PaintedAsync(page.Page);
        await page.Page.WaitForTimeoutAsync(300);
        Assert.Equal(resting, await PaintedAsync(page.Page));

        await page.Page.Locator("#sample-shape").SelectOptionAsync("right");
        await Assertions.Expect(page.Page.Locator(Canvas)).ToHaveAttributeAsync("data-moving", "true");
        await RestAsync(page.Page);

        Assert.NotEqual(resting, await PaintedAsync(page.Page));
    }

    [Fact]
    public async Task ReducedMotion_ShowsEveryShapeAtOnce()
    {
        await using var page = await shell.OpenAsync(shell.Address, "/bausteine", WebShell.DesktopWidth);
        await RestAsync(page.Page);

        var before = await PaintedAsync(page.Page);
        foreach (var shape in (string[])["reading", "search", "question", "picked", "right", "wrong", "ring", "curve", "card", "turned", "goal", "key", "tangle", "path"])
        {
            await page.Page.Locator("#sample-shape").SelectOptionAsync(shape);
            await page.Page.WaitForTimeoutAsync(200);
            var shown = await PaintedAsync(page.Page);
            Assert.NotEqual(before, shown);

            await page.Page.WaitForTimeoutAsync(200);
            Assert.Equal(shown, await PaintedAsync(page.Page));
            before = shown;
        }
    }

    [Fact]
    public async Task PageWithoutAShape_ShowsNoDrawing()
    {
        await using var page = await shell.OpenAsync(shell.Address, "/bausteine", WebShell.DesktopWidth);
        await Assertions.Expect(page.Page.Locator(Canvas)).ToBeVisibleAsync();

        await page.Page.Locator(".shell-footer").GetByRole(AriaRole.Link, new LocatorGetByRoleOptions { Name = "Datenschutz" }).ClickAsync();

        await Assertions.Expect(page.Page.Locator("h1")).ToContainTextAsync("Datenschutz");
        await Assertions.Expect(page.Page.Locator(Canvas)).ToBeHiddenAsync();
    }

    private static Task RestAsync(IPage page) =>
        Assertions.Expect(page.Locator(Canvas)).ToHaveAttributeAsync("data-moving", "false");

    private static Task<long[]> PaintedAsync(IPage page) => page.Locator(Canvas).EvaluateAsync<long[]>(Painted);
}
