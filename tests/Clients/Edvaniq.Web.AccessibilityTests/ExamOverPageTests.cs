using System.Text.Json;
using System.Text.Json.Nodes;

using Microsoft.Playwright;

namespace Edvaniq.Web.AccessibilityTests;

// #521: the question after an exam in a real browser, by keyboard and on small screens
public sealed class ExamOverPageTests(WebShell shell)
{
    private const string Heading = "#exam-over-heading";

    // Nothing behind an open dialog may take the focus, the browser's own controls may.
    private const string FocusBehind = "() => document.activeElement !== document.body && !document.activeElement.closest('dialog')";

    private const string FocusShown = """
        () => {
            const style = getComputedStyle(document.activeElement);
            return style.outlineStyle !== 'none' && parseFloat(style.outlineWidth) >= 2;
        }
        """;

    [Theory]
    [InlineData(320, false)]
    [InlineData(WebShell.PhoneWidth, false)]
    [InlineData(WebShell.DesktopWidth, false)]
    [InlineData(320, true)]
    [InlineData(WebShell.PhoneWidth, true)]
    [InlineData(WebShell.DesktopWidth, true)]
    public async Task Dialog_ReadsAtEveryWidth(int width, bool largeText)
    {
        await using var page = await OpenAsync(new Goals(), width);
        await Assertions.Expect(page.Page.Locator(Heading)).ToBeFocusedAsync();
        if (largeText)
        {
            await page.Page.EvaluateAsync("() => { document.documentElement.style.fontSize = '200%'; }");
        }

        var state = $"at {width} px{(largeText ? " with large text" : "")}";
        await CheckAsync(page.Page, $"the question {state}");

        await page.Page.Locator(".exam-over-new-date").ClickAsync();
        await Assertions.Expect(page.Page.Locator("#exam-over-date")).ToBeFocusedAsync();
        await page.Page.Locator(".exam-over-save").ClickAsync();
        await Assertions.Expect(page.Page.Locator("#exam-over-date-error")).ToContainTextAsync("Wähle einen Termin aus.");
        await CheckAsync(page.Page, $"the date {state}");
    }

    [Fact]
    public async Task Tab_StaysInTheDialog_AndEscapeLeavesTheGoal()
    {
        var goals = new Goals();
        await using var page = await OpenAsync(goals, WebShell.PhoneWidth);
        var keys = page.Page.Keyboard;
        await Assertions.Expect(page.Page.Locator(Heading)).ToBeFocusedAsync();

        foreach (var button in new[] { ".exam-over-complete", ".exam-over-new-date", ".exam-over-later" })
        {
            await keys.PressAsync("Tab");
            await Assertions.Expect(page.Page.Locator(button)).ToBeFocusedAsync();
            Assert.True(await page.Page.EvaluateAsync<bool>(FocusShown), $"The focus on {button} cannot be seen.");
        }

        for (var i = 0; i < 4; i++)
        {
            await keys.PressAsync("Tab");
            Assert.False(await page.Page.EvaluateAsync<bool>(FocusBehind), $"Tab {i + 4} left the dialog.");
        }

        await keys.PressAsync("Escape");

        await Assertions.Expect(page.Page.Locator("dialog")).ToBeHiddenAsync();
        await Assertions.Expect(page.Page.Locator("main h1")).ToBeFocusedAsync();
        Assert.Empty(goals.Sent);
    }

    [Fact]
    public async Task Dialog_StandsStill_AndKeepsTheHeadingsInOrder()
    {
        await using var page = await OpenAsync(new Goals(), WebShell.DesktopWidth);
        await Assertions.Expect(page.Page.Locator(Heading)).ToBeFocusedAsync();

        await AxeScan.AssertHeadingOrderAsync(page.Page, "the question after an exam");
        await ReducedMotionTests.AssertStandsStillAsync(page.Page, "the question after an exam", WebShell.DesktopWidth);
    }

    [Fact]
    public async Task KeyboardAlone_EndsTheGoal()
    {
        var goals = new Goals();
        await using var page = await OpenAsync(goals, WebShell.DesktopWidth);
        await Assertions.Expect(page.Page.Locator(Heading)).ToBeFocusedAsync();
        var planned = page.Page.WaitForRequestAsync("**/api/planning/plan/today");

        await page.Page.Keyboard.PressAsync("Tab");
        await page.Page.Keyboard.PressAsync("Enter");

        await planned;
        await Assertions.Expect(page.Page.Locator("dialog")).ToBeHiddenAsync();
        await Assertions.Expect(page.Page.Locator("main h1")).ToBeFocusedAsync();
        Assert.EndsWith("/completed", Assert.Single(goals.Sent).Url, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ANewDate_KeepsTheGoal()
    {
        var goals = new Goals();
        await using var page = await OpenAsync(goals, WebShell.PhoneWidth);
        await page.Page.Locator(".exam-over-new-date").ClickAsync();
        await page.Page.Locator("#exam-over-date").FillAsync("2027-06-01");

        await page.Page.Locator("#exam-over-date").PressAsync("Enter");

        await Assertions.Expect(page.Page.Locator("dialog")).ToBeHiddenAsync();
        Assert.Empty(page.PolicyViolations);
        using var sent = JsonDocument.Parse(Assert.Single(goals.Sent).Body);
        Assert.Equal("2027-06-01", sent.RootElement.GetProperty("examDate").GetString());
        Assert.Equal("UpperSecondary", sent.RootElement.GetProperty("level").GetString());
    }

    // #522: the only goal is deleted while its question is still open
    [Fact]
    public async Task ADeletedGoal_IsNotAskedAboutOnHome()
    {
        var goals = new Goals();
        await using var page = await OpenAsync(goals, WebShell.DesktopWidth);
        await Assertions.Expect(page.Page.Locator(Heading)).ToBeFocusedAsync();
        await page.LoadAsync($"{shell.Address}/lernziele/{Material.GoalId}/bearbeiten");
        await page.Page.GetByRole(AriaRole.Button, new() { Name = "Lernziel löschen", Exact = true }).ClickAsync();
        await page.Page.GetByRole(AriaRole.Button, new() { Name = "Endgültig löschen", Exact = true }).ClickAsync();
        await Assertions.Expect(page.Page.Locator(".goal-deleted")).ToBeVisibleAsync();
        var listed = page.Page.WaitForResponseAsync("**/api/planning/learning-goals");

        await page.Page.Locator(".shell-brand").ClickAsync();

        await listed;
        await Assertions.Expect(page.Page.Locator("main h1")).ToBeFocusedAsync();
        await page.Page.WaitForTimeoutAsync(500);
        await Assertions.Expect(page.Page.Locator("dialog")).ToBeHiddenAsync();
    }

    // The list comes late, the user is already in the menu
    [Fact]
    public async Task WithTheMenuOpen_NothingOpensOnTop()
    {
        var goals = new Goals { Hold = new() };
        await using var page = await OpenAsync(goals, WebShell.PhoneWidth, "/datenschutz");
        await page.Page.RunAndWaitForRequestAsync(() => page.Page.Locator(".shell-brand").ClickAsync(), "**/api/planning/learning-goals");
        await Assertions.Expect(page.Page.Locator("main h1")).ToBeFocusedAsync();
        await page.Page.Locator(".shell-menu-button").ClickAsync();
        var listed = page.Page.WaitForResponseAsync("**/api/planning/learning-goals");

        goals.Hold.SetResult();

        await listed;
        await page.Page.WaitForTimeoutAsync(500);
        await Assertions.Expect(page.Page.Locator("dialog")).ToBeHiddenAsync();
        await Assertions.Expect(page.Page.Locator(".shell-menu-button")).ToBeFocusedAsync();
    }

    private Task<ShellPage> OpenAsync(Goals goals, int width, string path = "/") => shell.OpenSignedInAsync(path, width, prepare: async browser =>
    {
        await Material.AnswerPlanAsync(browser, Material.Plan());
        await goals.AnswerAsync(browser);
    });

    private static async Task CheckAsync(IPage page, string state)
    {
        await ReflowTests.AssertFitsAsync(page, state);
        var overflow = await page.EvaluateAsync<int>("() => { const box = document.querySelector('dialog'); return box.scrollWidth - box.clientWidth; }");
        Assert.True(overflow <= 0, $"The dialog scrolls {overflow} px sideways: {state}.");
        await AxeScan.AssertNoViolationsAsync(page, state);
    }

    // One goal with a long name whose exam is over, as Planning keeps it
    private sealed class Goals
    {
        private readonly JsonObject goal = JsonSerializer.SerializeToNode(Material.Goals[0])!.AsObject();

        public Goals() => goal["status"] = "needsDecision";

        public TaskCompletionSource? Hold { get; init; }

        public List<(string Url, string Body)> Sent { get; } = [];

        private bool deleted;

        public async Task AnswerAsync(IPage page)
        {
            await page.RouteAsync("**/api/planning/learning-goals", async route =>
            {
                if (Hold is { } hold)
                {
                    await hold.Task;
                }

                await FulfillAsync(route, deleted ? [] : new JsonArray(goal.DeepClone()));
            });
            await page.RouteAsync("**/api/flashcards/cards/own-counts", route => FulfillAsync(route, new JsonObject { ["topics"] = new JsonArray() }));
            await page.RouteAsync("**/api/planning/learning-goals/**", route =>
            {
                if (route.Request.Method == "GET")
                {
                    return FulfillAsync(route, goal);
                }

                if (route.Request.Method == "DELETE")
                {
                    deleted = true;
                    return route.FulfillAsync(new() { Status = 204 });
                }

                var completes = route.Request.Url.EndsWith("/completed", StringComparison.Ordinal);
                Sent.Add((route.Request.Url, route.Request.PostData ?? ""));
                goal["status"] = completes ? "completed" : "active";
                return FulfillAsync(route, goal);
            });
        }

        private static Task FulfillAsync(IRoute route, JsonNode body) =>
            route.FulfillAsync(new() { Status = 200, ContentType = "application/json", Body = body.ToJsonString() });
    }
}