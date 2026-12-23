using Microsoft.Playwright;

namespace Edvaniq.Web.AccessibilityTests;

// #475: reporting on a small phone with the keyboard only. The focus never gets lost, each state passes axe-core.
public sealed class ReportPageTests(WebShell shell)
{
    private const int SmallestPhone = 320;

    // WCAG 2.5.5 asks for 44 CSS pixels.
    private const float SmallestTarget = 44;

    [Fact]
    public async Task Question_FromTheErrorToTheNextOne()
    {
        var path = $"/themen/{Material.TopicId}/ueben";
        var sent = new List<string>();
        await using var page = await shell.OpenSignedInAsync(path, SmallestPhone, prepare: async browser =>
        {
            await Material.AnswerQuizAsync(browser);
            await FlagAsync(browser, "**/api/assessment/questions/*/flag", sent, failures: 1);
        });

        await ReportAsync(page.Page, path, "Frage melden");

        var alert = page.Page.Locator(".report [role=alert]");
        await Assertions.Expect(alert).ToContainTextAsync("Deine Meldung ist nicht angekommen.");
        var wrong = page.Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Inhalt stimmt nicht" });
        await Assertions.Expect(wrong).ToBeFocusedAsync();
        await CheckAsync(page.Page, $"{path} with a report that failed");
        await page.Page.Keyboard.PressAsync("Enter");

        var heading = page.Page.Locator("#quiz-reported-heading");
        await Assertions.Expect(heading).ToHaveTextAsync("Du hast diese Frage gemeldet.");
        await Assertions.Expect(heading).ToBeFocusedAsync();
        await Assertions.Expect(page.Page.Locator("legend")).ToHaveCountAsync(0);
        await CheckAsync(page.Page, $"{path} with a reported question");
        Assert.Equal(["""{"reason":"wrong"}""", """{"reason":"wrong"}"""], sent);

        await page.Page.Keyboard.PressAsync("Tab");
        await Assertions.Expect(page.Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Nächste Frage" })).ToBeFocusedAsync();
        await page.Page.Keyboard.PressAsync("Enter");
        await Assertions.Expect(page.Page.Locator("legend")).ToBeFocusedAsync();
    }

    [Fact]
    public async Task Summary_GoesAndTheOtherLengthsStay()
    {
        var path = $"/themen/{Material.TopicId}/zusammenfassung";
        var sent = new List<string>();
        await using var page = await shell.OpenSignedInAsync(path, SmallestPhone, prepare: async browser =>
        {
            await SummaryPageTests.AnswerSummariesAsync(browser);
            await FlagAsync(browser, "**/api/content/topics/*/summaries/standard/flag", sent);
        });

        await ReportAsync(page.Page, path, "Zusammenfassung melden");

        await Assertions.Expect(page.Page.Locator(".summary-reported")).ToContainTextAsync("Du hast diese Zusammenfassung gemeldet.");
        await Assertions.Expect(page.Page.Locator(".summary-reported")).ToBeFocusedAsync();
        await Assertions.Expect(page.Page.Locator(".summary-text")).ToHaveCountAsync(0);
        await CheckAsync(page.Page, $"{path} with a reported summary");
        Assert.Equal(["""{"reason":"wrong"}"""], sent);

        await page.Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Kurz" }).ClickAsync();
        await Assertions.Expect(page.Page.Locator(".summary-text p")).ToHaveTextAsync(["Kurz gesagt: Licht wird zu Zucker."]);
    }

    [Fact]
    public async Task Block_ReportedQuestion_IsNoLongerCounted()
    {
        var path = $"/themen/{Material.TopicId}/quiz/{Material.BlockId}";
        await using var page = await shell.OpenSignedInAsync(path, SmallestPhone, prepare: async browser =>
        {
            await Material.AnswerBlockQuizAsync(browser, []);
            await FlagAsync(browser, "**/api/assessment/questions/*/flag", []);
        });
        await Assertions.Expect(page.Page.Locator(".block-quiz-progress")).ToHaveTextAsync("Frage 1 von 3");

        await ReportAsync(page.Page, path, "Frage melden");
        await Assertions.Expect(page.Page.Locator("#quiz-reported-heading")).ToBeFocusedAsync();
        await page.Page.Keyboard.PressAsync("Tab");
        await page.Page.Keyboard.PressAsync("Enter");

        await Assertions.Expect(page.Page.Locator(".block-quiz-progress")).ToHaveTextAsync("Frage 1 von 2");
        await Assertions.Expect(page.Page.Locator("legend")).ToBeFocusedAsync();
    }

    // Opens the choice, cancels once and reports with the first reason, all by keyboard.
    private static async Task ReportAsync(IPage page, string path, string name)
    {
        var open = page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = name });
        await Assertions.Expect(open).ToBeVisibleAsync();
        await AssertLargeEnoughAsync(open);
        await CheckAsync(page, $"{path} with the report button");
        await open.FocusAsync();
        await page.Keyboard.PressAsync("Enter");
        await Assertions.Expect(page.Locator(".report-heading")).ToBeFocusedAsync();
        await CheckAsync(page, $"{path} with the reasons");
        foreach (var way in await page.Locator(".report button").AllAsync())
        {
            await AssertLargeEnoughAsync(way);
        }

        for (var i = 0; i < 4; i++)
        {
            await page.Keyboard.PressAsync("Tab");
        }

        await Assertions.Expect(page.Locator(".report-cancel")).ToBeFocusedAsync();
        await page.Keyboard.PressAsync("Enter");
        await Assertions.Expect(open).ToBeFocusedAsync();

        await page.Keyboard.PressAsync("Enter");
        await Assertions.Expect(page.Locator(".report-heading")).ToBeFocusedAsync();
        await page.Keyboard.PressAsync("Tab");
        await page.Keyboard.PressAsync("Enter");
    }

    private static Task FlagAsync(IPage page, string url, List<string> sent, int failures = 0) =>
        page.RouteAsync(url, route =>
        {
            sent.Add(route.Request.PostData ?? "");
            return route.FulfillAsync(new RouteFulfillOptions { Status = sent.Count <= failures ? 502 : 204 });
        });

    private static async Task CheckAsync(IPage page, string state)
    {
        var overflow = await page.EvaluateAsync<int>("() => document.documentElement.scrollWidth - document.documentElement.clientWidth");
        Assert.True(overflow <= 0, $"The page scrolls {overflow} px sideways.");
        await AxeScan.AssertNoViolationsAsync(page, $"{state} at {SmallestPhone} px");
    }

    private static async Task AssertLargeEnoughAsync(ILocator target)
    {
        var box = await target.BoundingBoxAsync();
        Assert.NotNull(box);
        Assert.True(box.Height >= SmallestTarget && box.Width >= SmallestTarget, $"The target is {box.Width} x {box.Height} px.");
    }
}