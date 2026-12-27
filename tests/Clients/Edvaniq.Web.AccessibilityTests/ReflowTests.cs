using Microsoft.Playwright;

namespace Edvaniq.Web.AccessibilityTests;

// #296: every page of M2 at 320 px, with large text and by Tab
public sealed class ReflowTests(WebShell shell)
{
    private const int Narrow = 320;

    private const string Overflow = "() => document.documentElement.scrollWidth - document.documentElement.clientWidth";

    // Drawings may be cut, text may not
    private const string CutOffBelow = """
        () => [...document.querySelectorAll("body *")]
            .filter(e => e.getClientRects().length > 0 && e.innerText?.trim() && !e.closest(".visually-hidden") && !e.matches(".skip-link, input, textarea, select"))
            .filter(e => ["hidden", "clip"].includes(getComputedStyle(e).overflowY) && e.scrollHeight > e.clientHeight + 1)
            .map(e => e.tagName.toLowerCase() + (e.id ? "#" + e.id : "") + [...e.classList].map(c => "." + c).join(""))
        """;

    // Text cut off by its own box does not widen the page.
    private const string CutOff = """
        () => [...document.querySelectorAll("body *")]
            .filter(e => e.getClientRects().length > 0 && !e.closest(".visually-hidden") && !e.matches(".skip-link, input, textarea, select"))
            .filter(e => ["hidden", "clip"].includes(getComputedStyle(e).overflowX) && e.scrollWidth > e.clientWidth + 1)
            .map(e => e.tagName.toLowerCase() + (e.id ? "#" + e.id : "") + [...e.classList].map(c => "." + c).join(""))
        """;

    // What Tab has to stop at, a group of radio buttons counts once.
    private const string Stops = """
        () => {
            const groups = new Set();
            window.tabStops = [...document.querySelectorAll("a[href], button, input, select, textarea, summary, [tabindex]")]
                .filter(e => e.tabIndex >= 0 && !e.matches(":disabled") && e.getClientRects().length > 0 && e.checkVisibility({ visibilityProperty: true }))
                .filter(e => e.type !== "radio" || (!groups.has(e.name) && groups.add(e.name)));
            document.activeElement?.blur();
            return window.tabStops.map(e => e.outerHTML.slice(0, 120));
        }
        """;

    private const string Stop = """
        () => {
            const element = document.activeElement;
            const style = getComputedStyle(element);
            const box = element.getBoundingClientRect();
            const top = document.elementFromPoint(box.left + box.width / 2, box.top + Math.min(box.height / 2, 20));
            const uncovered = !!top && (element.contains(top) || top.contains(element));
            return {
                index: window.tabStops.findIndex(e => e === element || (e.type === "radio" && e.name === element.name)),
                shown: style.outlineStyle !== "none" && parseFloat(style.outlineWidth) >= 2 && uncovered,
            };
        }
        """;

    private static readonly string[] Public =
        ["/", "/registrieren", "/konto/bestaetigen", "/login", "/konto/passwort-vergessen", "/konto/passwort-neu", "/konto/loeschung", "/nutzungsbedingungen", "/datenschutz", "/ki-kennzeichnung", "/open-source"];

    private static readonly string[] SignedIn = ["/lernziele/neu", "/lernziele", "/themen", "/themen/verzeichnis", "/karten", "/karten/neu", "/einstellungen", "/einstellungen/konto-loeschen"];

    public static TheoryData<string> Pages { get; } = [.. Public, .. SignedIn];

    [Theory]
    [MemberData(nameof(Pages))]
    public async Task Page_FitsANarrowScreen(string path)
    {
        await using var page = await OpenAsync(path, Narrow);

        await AssertFitsAsync(page.Page, $"{path} at {Narrow} px");
    }

    [Theory]
    [MemberData(nameof(Pages))]
    public async Task Page_FitsWithTextAtTwiceItsSize(string path)
    {
        await using var page = await OpenAsync(path, WebShell.PhoneWidth);
        await page.Page.EvaluateAsync("() => { document.documentElement.style.fontSize = '200%'; }");

        await AssertFitsAsync(page.Page, $"{path} at {WebShell.PhoneWidth} px with large text");

        await page.Page.SetViewportSizeAsync(WebShell.DesktopWidth, 800);
        await AssertFitsAsync(page.Page, $"{path} at {WebShell.DesktopWidth} px with large text");
    }

    // The styles of the shell reach these pages too.
    [Theory]
    [InlineData("/", Narrow)]
    [InlineData("/", WebShell.DesktopWidth)]
    [InlineData("/plan", Narrow)]
    [InlineData("/plan", WebShell.DesktopWidth)]
    public async Task LearningPage_FitsTheScreen(string path, int width)
    {
        await using var page = await shell.OpenSignedInAsync(path, width, prepare: browser => Material.AnswerPlanAsync(browser, Material.Plan()));
        await Assertions.Expect(page.Page.Locator("main h1")).ToBeVisibleAsync();

        await AssertFitsAsync(page.Page, $"{path} at {width} px");
    }

    [Theory]
    [InlineData(Narrow)]
    [InlineData(WebShell.DesktopWidth)]
    public async Task Runner_FitsTheScreen(int width)
    {
        await using var page = await shell.OpenSignedInAsync($"/lernen/{Material.BlockId}", width, prepare: async browser =>
        {
            await Material.AnswerPlanAsync(browser, Material.Plan());
            await Material.AnswerSessionAsync(browser, [], []);
        });
        await Assertions.Expect(page.Page.Locator(".summary-text p").First).ToBeVisibleAsync();

        await AssertFitsAsync(page.Page, $"the runner at {width} px");
    }

    [Theory]
    [MemberData(nameof(Pages))]
    public async Task Tab_ReachesEveryControl_InOrder_WithAVisibleFocus(string path)
    {
        await using var page = await OpenAsync(path, WebShell.PhoneWidth);

        await AssertTabWalkAsync(page.Page, path);
    }

    internal static async Task AssertTabWalkAsync(IPage page, string path)
    {
        var stops = await page.EvaluateAsync<string[]>(Stops);
        Assert.NotEmpty(stops);
        await page.Locator(".skip-link").FocusAsync();

        for (var i = 0; i < stops.Length; i++)
        {
            var stop = await page.EvaluateAsync<TabStop>(Stop);
            Assert.True(stop.Index == i, $"Stop {i} on {path} should be {stops[i]}, but Tab is at {(stop.Index < 0 ? "no known stop" : stops[stop.Index])}.");
            Assert.True(stop.Shown, $"The focus on {stops[i]} on {path} cannot be seen.");
            await page.Keyboard.PressAsync("Tab");

            // A date field has its own stops inside: day, month, year and the calendar.
            for (var part = 0; part < 3 && stops[i].Contains("type=\"date\"", StringComparison.Ordinal); part++)
            {
                if ((await page.EvaluateAsync<TabStop>(Stop)).Index == i)
                {
                    await page.Keyboard.PressAsync("Tab");
                }
            }
        }
    }

    // The spacing of WCAG 1.4.12
    internal static async Task AssertFitsWithTextSpacingAsync(IPage page, string where)
    {
        await page.EvaluateAsync("""
            () => {
                const spacing = new CSSStyleSheet();
                spacing.replaceSync(`
                    * { line-height: 1.5 !important; letter-spacing: 0.12em !important; word-spacing: 0.16em !important; }
                    p { margin-bottom: 2em !important; }`);
                document.adoptedStyleSheets = [...document.adoptedStyleSheets, spacing];
            }
            """);
        await AssertFitsAsync(page, where);
        var cutOff = await page.EvaluateAsync<string[]>(CutOffBelow);
        Assert.True(cutOff.Length == 0, $"Cut off below: {string.Join(", ", cutOff)}, {where}.");
        await page.EvaluateAsync("() => { document.adoptedStyleSheets = document.adoptedStyleSheets.slice(0, -1); }");
    }

    internal static async Task AssertFitsAsync(IPage page, string where)
    {
        var overflow = await page.EvaluateAsync<int>(Overflow);
        Assert.True(overflow <= 0, $"The page scrolls {overflow} px sideways: {where}.");
        var cutOff = await page.EvaluateAsync<string[]>(CutOff);
        Assert.True(cutOff.Length == 0, $"Cut off: {string.Join(", ", cutOff)}, {where}.");
    }

    private async Task<ShellPage> OpenAsync(string path, int width)
    {
        if (Public.Contains(path))
        {
            var open = await shell.OpenAsync(shell.Address, path, width);
            await Assertions.Expect(open.Page.Locator(Settled(path))).ToBeVisibleAsync();
            return open;
        }

        var page = await shell.OpenSignedInAsync(path, width, prepare: browser => path switch
        {
            "/themen/verzeichnis" => TopicDirectoryPageTests.AnswerAsync(browser),
            "/karten" or "/karten/neu" => CardListPageTests.AnswerAsync(browser),
            _ => Task.CompletedTask,
        });
        await ShellScanTests.WaitForContentAsync(page.Page, path);
        return page;
    }

    // The account pages show their form only after a first look at the link or the versions.
    private static string Settled(string path) => path switch
    {
        "/registrieren" => "#registration-consent",
        "/konto/bestaetigen" => "#confirmation-email",
        "/konto/passwort-neu" => "#reset-new",
        _ => "main h1",
    };

    private sealed class TabStop
    {
        public int Index { get; set; }

        public bool Shown { get; set; }
    }
}