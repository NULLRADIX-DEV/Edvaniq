using System.Text.RegularExpressions;

using Microsoft.Playwright;

namespace Edvaniq.Web.AccessibilityTests;

// #409: each case of the main button by keyboard only, axe finds nothing
public sealed class LearnNowPageTests(WebShell shell)
{
    [Theory]
    [InlineData(WebShell.PhoneWidth)]
    [InlineData(WebShell.DesktopWidth)]
    public async Task OpenPlan_StartsTheNextBlock(int width)
    {
        List<string> calls = [];
        await using var page = await shell.OpenSignedInAsync("/", width, prepare: async browser =>
        {
            await Material.AnswerPlanAsync(browser, Material.Plan(done: 1));
            await Material.AnswerSessionAsync(browser, calls, []);
        });
        var button = page.Page.Locator(".learn-now-button");
        await Assertions.Expect(button).ToHaveTextAsync("Jetzt lernen zu „Lichtreaktion“");
        await AssertCleanAsync(page.Page, "/ with an open block", width);

        await PressAsync(page.Page, button);

        await Assertions.Expect(page.Page).ToHaveURLAsync(new Regex($"/lernen/{Material.BlockId}$"));
        await Assertions.Expect(page.Page.Locator("#runner-heading")).ToHaveTextAsync("Schritt 1 von 3: Neues Thema");
        Assert.Equal(["start", "advance 1"], Snapshot(calls));
    }

    [Theory]
    [InlineData(WebShell.PhoneWidth)]
    [InlineData(WebShell.DesktopWidth)]
    public async Task DonePlan_StartsABonusReview(int width)
    {
        List<string> calls = [];
        await using var page = await shell.OpenSignedInAsync("/", width, prepare: async browser =>
        {
            await Material.AnswerPlanAsync(browser, Material.Plan(done: 3));
            await Material.AnswerSessionAsync(browser, calls, []);
        });
        var button = page.Page.Locator(".learn-now-button");
        await Assertions.Expect(button).ToHaveTextAsync("Bonus-Wiederholung starten");
        await AssertCleanAsync(page.Page, "/ with the plan done", width);

        await PressAsync(page.Page, button);

        await Assertions.Expect(page.Page).ToHaveURLAsync(new Regex("/lernen/bonus$"));
        await Assertions.Expect(page.Page.Locator("h1")).ToHaveTextAsync("Bonus-Wiederholung");
        await Assertions.Expect(page.Page.Locator("#runner-heading")).ToHaveTextAsync("Schritt 1 von 2: Quiz");
        Assert.Equal(["bonus", "advance 1"], Snapshot(calls));
        await AssertCleanAsync(page.Page, "/lernen/bonus", width);
    }

    [Theory]
    [InlineData(WebShell.PhoneWidth)]
    [InlineData(WebShell.DesktopWidth)]
    public async Task NoGoal_LeadsIntoTheWizard(int width)
    {
        await using var page = await shell.OpenSignedInAsync("/", width, prepare: browser =>
            Material.AnswerPlanAsync(browser, [], Material.Document("Ready"), Material.Plan("noTopics")));
        var button = page.Page.Locator(".learn-now-button");
        await Assertions.Expect(button).ToHaveTextAsync("Lernziel anlegen");
        await AssertCleanAsync(page.Page, "/ without a goal", width);

        await PressAsync(page.Page, button);

        await Assertions.Expect(page.Page).ToHaveURLAsync(new Regex("/lernziele/neu$"));
    }

    // Tab until the button has the focus, at most 40 times, then Enter.
    private static async Task PressAsync(IPage page, ILocator target)
    {
        for (var i = 0; i < 40 && !await target.EvaluateAsync<bool>("element => element === document.activeElement"); i++)
        {
            await page.Keyboard.PressAsync("Tab");
        }

        await Assertions.Expect(target).ToBeFocusedAsync();
        await page.Keyboard.PressAsync("Enter");
    }

    private static async Task AssertCleanAsync(IPage page, string state, int width)
    {
        var overflow = await page.EvaluateAsync<int>("() => document.documentElement.scrollWidth - document.documentElement.clientWidth");
        Assert.True(overflow <= 0, $"The page scrolls {overflow} px sideways ({state} at {width} px).");
        await AxeScan.AssertNoViolationsAsync(page, $"{state} at {width} px");
    }

    // The stubs answer from the browser's threads and write under the lock of calls.
    private static List<string> Snapshot(List<string> calls)
    {
        lock (calls)
        {
            return [.. calls];
        }
    }
}