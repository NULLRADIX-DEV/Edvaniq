using Microsoft.Playwright;

namespace Edvaniq.Web.AccessibilityTests;

// #325: offline hints in material, topics and goals pass axe and recover by keyboard or by themselves
public sealed class ConnectionLossPageTests(WebShell shell)
{
    private const string Advice = "Prüf deine Internetverbindung.";

    [Fact]
    public async Task MaterialList_GoesOnByItself_WhenTheConnectionIsBack()
    {
        var offline = false;
        await using var page = await shell.OpenSignedInAsync("/themen", WebShell.PhoneWidth, prepare: async browser =>
        {
            await Material.AnswerAsync(
                browser,
                documents: [new[] { Material.Document("Analyzing") }, new[] { Material.Document("Ready") }],
                topics: [Array.Empty<object>(), Material.Topics]);
            await browser.RouteAsync("**/api/content/documents", route =>
                Volatile.Read(ref offline) && route.Request.Method == "GET" ? route.AbortAsync("internetdisconnected") : route.FallbackAsync());
        });
        var status = page.Page.Locator(".material-status");
        await Assertions.Expect(status).ToContainTextAsync("wird analysiert");

        Volatile.Write(ref offline, true);

        await Assertions.Expect(status).ToContainTextAsync("Der Stand ließ sich gerade nicht laden.", new LocatorAssertionsToContainTextOptions { Timeout = 30_000 });
        await Assertions.Expect(status).ToContainTextAsync("Die Seite fragt von selbst weiter nach.");
        await AssertPlainAsync(status);
        await Assertions.Expect(page.Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Erneut versuchen" })).ToBeVisibleAsync();
        await AxeScan.AssertNoViolationsAsync(page.Page, $"/themen without connection at {WebShell.PhoneWidth} px");

        Volatile.Write(ref offline, false);

        await Assertions.Expect(status).ToContainTextAsync("sind da", new LocatorAssertionsToContainTextOptions { Timeout = 60_000 });
        await Assertions.Expect(status).ToContainTextAsync("Die Verbindung steht wieder.");
        await Assertions.Expect(page.Page.Locator(".topic-list")).ToContainTextAsync("Photosynthese");
        await AxeScan.AssertNoViolationsAsync(page.Page, $"/themen with the connection back at {WebShell.PhoneWidth} px");
    }

    [Fact]
    public async Task TopicDirectory_SaysSo_AndRetriesByKeyboard()
    {
        await using var page = await shell.OpenSignedInAsync("/themen/verzeichnis", WebShell.PhoneWidth, prepare: async browser =>
        {
            await TopicDirectoryPageTests.AnswerAsync(browser);
            await AbortFirstAsync(browser, "**/api/knowledge/topics?includeHidden=true");
        });
        var status = page.Page.Locator(".directory-status");
        await Assertions.Expect(status).ToContainTextAsync("Das Themenverzeichnis ließ sich gerade nicht laden.");
        await AssertPlainAsync(status);
        await AxeScan.AssertNoViolationsAsync(page.Page, $"/themen/verzeichnis without connection at {WebShell.PhoneWidth} px");

        await RetryByKeyboardAsync(page.Page, "Erneut versuchen");

        await Assertions.Expect(page.Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Photosynthese", Exact = true })).ToBeVisibleAsync();
    }

    [Fact]
    public async Task GoalList_SaysSo_AndRetriesByKeyboard()
    {
        await using var page = await shell.OpenSignedInAsync("/lernziele", WebShell.PhoneWidth, prepare: async browser =>
        {
            await Material.AnswerGoalListAsync(browser, Material.Goals);
            await AbortFirstAsync(browser, "**/api/planning/learning-goals");
        });
        var status = page.Page.Locator(".goal-list-status");
        await Assertions.Expect(status).ToContainTextAsync("Deine Lernziele ließen sich gerade nicht laden.");
        await AssertPlainAsync(status);
        await AxeScan.AssertNoViolationsAsync(page.Page, $"/lernziele without connection at {WebShell.PhoneWidth} px");

        await RetryByKeyboardAsync(page.Page, "Erneut versuchen");

        await Assertions.Expect(page.Page.Locator(".goal-card")).ToHaveCountAsync(2);
    }

    // input stays, saving again by keyboard sends it
    [Fact]
    public async Task GoalWizard_KeepsTheInput_AndSavesAgainByKeyboard()
    {
        var created = new List<string>();
        await using var page = await shell.OpenSignedInAsync("/lernziele/neu", WebShell.PhoneWidth, prepare: async browser =>
        {
            await Material.AnswerGoalsAsync(browser, created);
            await AbortFirstAsync(browser, "**/api/planning/learning-goals", "POST");
        });
        var next = page.Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Weiter", Exact = true });
        await page.Page.Locator("#goal-kind-FreeLearning").CheckAsync();
        await next.ClickAsync();
        await page.Page.Locator("#goal-name").FillAsync("C# lernen");
        for (var step = 2; step < 5; step++)
        {
            await next.ClickAsync();
        }

        await page.Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Speichern", Exact = true }).ClickAsync();

        var status = page.Page.Locator(".goal-status");
        await Assertions.Expect(status).ToContainTextAsync("Dein Lernziel ließ sich gerade nicht speichern.");
        await AssertPlainAsync(status);
        await Assertions.Expect(page.Page.Locator(".goal-summary")).ToContainTextAsync("C# lernen");
        await AxeScan.AssertNoViolationsAsync(page.Page, $"/lernziele/neu without connection at {WebShell.PhoneWidth} px");

        await RetryByKeyboardAsync(page.Page, "Speichern");

        await Assertions.Expect(page.Page).ToHaveURLAsync(new System.Text.RegularExpressions.Regex("/lernziele/[0-9a-f-]{36}/start$"));
        Assert.Contains("\"name\":\"C# lernen\"", Assert.Single(created));
    }

    // only the first call fails, later ones fall back to the routes set up before
    private static Task AbortFirstAsync(IPage page, string url, string method = "GET")
    {
        var calls = 0;
        return page.RouteAsync(url, route =>
            route.Request.Method == method && Interlocked.Increment(ref calls) == 1
                ? route.AbortAsync("internetdisconnected")
                : route.FallbackAsync());
    }

    private static async Task RetryByKeyboardAsync(IPage page, string name)
    {
        await page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = name, Exact = true }).FocusAsync();
        await page.Keyboard.PressAsync("Enter");
    }

    // advice and trace id only, never what the browser or server said
    private static async Task AssertPlainAsync(ILocator status)
    {
        await Assertions.Expect(status).ToContainTextAsync(Advice);
        var text = await status.InnerTextAsync();
        foreach (var technical in new[] { "Exception", "HTTP", "ERR_", "internetdisconnected", "fetch" })
        {
            Assert.DoesNotContain(technical, text, StringComparison.OrdinalIgnoreCase);
        }
    }
}