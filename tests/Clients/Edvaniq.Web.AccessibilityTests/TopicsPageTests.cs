using System.Text.RegularExpressions;

using Microsoft.Playwright;

namespace Edvaniq.Web.AccessibilityTests;

// The topics page on a phone: pasting a text and sending it works with the thumb, nothing scrolls sideways, and the
// topics come in by themselves. Each state passes axe-core.
public sealed class TopicsPageTests(WebShell shell)
{
    // WCAG 2.5.5 asks for 44 CSS pixels.
    private const float SmallestTarget = 44;

    [Fact]
    public async Task PasteAndSend_OnAPhone_BringsTheTopics()
    {
        await using var page = await shell.OpenSignedInAsync("/themen", WebShell.PhoneWidth, prepare: browser =>
            Material.AnswerAsync(browser, documents: [Array.Empty<object>(), new[] { Material.Document("Ready") }], topics: [Array.Empty<object>(), Material.Topics]));
        var text = page.Page.GetByLabel("Text", new PageGetByLabelOptions { Exact = true });
        var send = page.Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Themen erkennen" });
        await Assertions.Expect(page.Page.Locator(".material-status")).ToContainTextAsync("Zu diesem Lernziel gibt es noch kein Material.");

        await AssertLargeEnoughAsync(text);
        await AssertLargeEnoughAsync(send);
        await AssertLargeEnoughAsync(page.Page.GetByLabel("Titel"));

        await Material.ConfirmAsync(page.Page);
        await text.FillAsync("Die Photosynthese wandelt Lichtenergie in chemische Energie um.");
        await send.ClickAsync();

        await Assertions.Expect(page.Page.Locator(".topic-list")).ToContainTextAsync("Photosynthese", new LocatorAssertionsToContainTextOptions { Timeout = 30_000 });
        await Assertions.Expect(page.Page.Locator(".material-status")).ToContainTextAsync("sind da");
        await Assertions.Expect(text).ToHaveValueAsync("");

        // Sent, the form folds up and its button has the focus.
        await Assertions.Expect(text).ToBeHiddenAsync();
        await Assertions.Expect(page.Page.Locator("#material-add-toggle")).ToBeFocusedAsync();
        await AssertNoSidewaysScrollAsync(page.Page);
        await AxeScan.AssertNoViolationsAsync(page.Page, $"/themen with topics at {WebShell.PhoneWidth} px");
    }

    // Folding the form up and looking at the other kind both leave a typed text alone, only by keyboard.
    [Theory]
    [InlineData(WebShell.PhoneWidth)]
    [InlineData(WebShell.DesktopWidth)]
    public async Task AddingMaterial_FoldsUp_AndKeepsTheText_ByKeyboard(int width)
    {
        await using var page = await shell.OpenSignedInAsync("/themen", width, prepare: browser =>
            Material.AnswerAsync(browser, documents: [new[] { Material.Document("Ready") }], topics: [Material.Topics]));
        var keys = page.Page.Keyboard;
        var toggle = page.Page.Locator("#material-add-toggle");
        var text = page.Page.Locator("#paste-text");
        await Assertions.Expect(toggle).ToHaveAttributeAsync("aria-expanded", "false");
        await Assertions.Expect(text).ToBeHiddenAsync();

        await toggle.PressAsync("Enter");
        await Assertions.Expect(toggle).ToBeFocusedAsync();
        await text.FocusAsync();
        await keys.TypeAsync("Halb getippt");
        await page.Page.GetByRole(AriaRole.Radio, new PageGetByRoleOptions { Name = "Text einfügen" }).FocusAsync();
        await keys.PressAsync("ArrowRight");
        await Assertions.Expect(page.Page.Locator("#upload-file")).ToBeVisibleAsync();
        await Assertions.Expect(text).ToBeHiddenAsync();
        foreach (var target in await page.Page.Locator(".material-bar > *, .add-kind-choice, .material-list-title button").AllAsync())
        {
            await AssertLargeEnoughAsync(target);
        }

        await AssertNoSidewaysScrollAsync(page.Page);
        await AxeScan.AssertNoViolationsAsync(page.Page, $"/themen adding a file at {width} px");
        await keys.PressAsync("ArrowLeft");
        await toggle.PressAsync("Enter");
        await Assertions.Expect(page.Page.Locator(".material-draft")).ToHaveTextAsync("Dein angefangener Text ist noch da.");
        await AxeScan.AssertNoViolationsAsync(page.Page, $"/themen folded up at {width} px");

        await toggle.PressAsync("Enter");
        await Assertions.Expect(text).ToHaveValueAsync("Halb getippt");
    }

    // #278: without the tick nothing goes up and the field says why, with it the text carries the version.
    [Fact]
    public async Task PasteWithoutTheTick_OnAPhone_IsHeldBack_AndWithItGoesUp()
    {
        var posted = new List<string?>();
        await using var page = await shell.OpenSignedInAsync("/themen", WebShell.PhoneWidth, prepare: async browser =>
        {
            await Material.AnswerAsync(browser, documents: [Array.Empty<object>(), new[] { Material.Document("Ready") }], topics: [Array.Empty<object>(), Material.Topics]);
            browser.Request += (_, request) =>
            {
                if (request.Method == "POST" && request.Url.EndsWith("/api/content/documents", StringComparison.Ordinal))
                {
                    posted.Add(request.PostData);
                }
            };
        });
        var confirmation = Material.Confirmation(page.Page);
        await Assertions.Expect(page.Page.Locator(".material-status")).ToContainTextAsync("Zu diesem Lernziel gibt es noch kein Material.");
        await AssertLargeEnoughAsync(page.Page.Locator("label[for=material-confirm]"));

        await page.Page.GetByLabel("Text", new PageGetByLabelOptions { Exact = true }).FillAsync("Die Photosynthese wandelt Lichtenergie in chemische Energie um.");
        await page.Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Themen erkennen" }).ClickAsync();

        await Assertions.Expect(page.Page.Locator("#material-confirm-message")).ToHaveTextAsync(
            "Bestätige, dass du nur eigenes oder erlaubtes Material ohne Daten anderer Personen hochlädst.");
        await Assertions.Expect(confirmation).ToHaveAttributeAsync("aria-invalid", "true");
        await AssertNoSidewaysScrollAsync(page.Page);
        await AxeScan.AssertNoViolationsAsync(page.Page, $"/themen without the confirmation at {WebShell.PhoneWidth} px");
        Assert.Empty(posted);

        await confirmation.CheckAsync();
        await page.Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Themen erkennen" }).ClickAsync();

        await Assertions.Expect(page.Page.Locator(".topic-list")).ToContainTextAsync("Photosynthese", new LocatorAssertionsToContainTextOptions { Timeout = 30_000 });
        await Assertions.Expect(page.Page.Locator("#material-confirm-message")).ToHaveTextAsync("");
        Assert.Contains("\"confirmation\":\"material-1\"", Assert.Single(posted));
        await AxeScan.AssertNoViolationsAsync(page.Page, $"/themen confirmed at {WebShell.PhoneWidth} px");
    }

    [Theory]
    [InlineData(WebShell.PhoneWidth)]
    [InlineData(WebShell.DesktopWidth)]
    public async Task WithoutADocument_HasNoViolations(int width)
    {
        await using var page = await shell.OpenSignedInAsync("/themen", width, prepare: browser =>
            Material.AnswerAsync(browser, documents: [Array.Empty<object>()], topics: [Array.Empty<object>()]));
        await Assertions.Expect(page.Page.Locator(".material-status")).ToContainTextAsync("Zu diesem Lernziel gibt es noch kein Material.");

        await AssertNoSidewaysScrollAsync(page.Page);
        await AxeScan.AssertNoViolationsAsync(page.Page, $"/themen without a document at {width} px");
    }

    [Theory]
    [InlineData(WebShell.PhoneWidth)]
    [InlineData(WebShell.DesktopWidth)]
    public async Task WhileAnalyzing_HasNoViolations(int width)
    {
        await using var page = await shell.OpenSignedInAsync("/themen", width, prepare: browser =>
            Material.AnswerAsync(browser, documents: [new[] { Material.Document("Analyzing") }], topics: [Array.Empty<object>()]));
        await Assertions.Expect(page.Page.Locator(".material-status")).ToContainTextAsync("wird analysiert");

        await AxeScan.AssertNoViolationsAsync(page.Page, $"/themen while analyzing at {width} px");
    }

    // #555: several at once, the newest one waits for the AI and the oldest one failed
    [Theory]
    [InlineData(320)]
    [InlineData(WebShell.DesktopWidth)]
    public async Task SeveralAnalyses_ShowTheirSteps_AndTheCount(int width)
    {
        await using var page = await shell.OpenSignedInAsync("/themen", width, prepare: AnswerSeveralAnalysesAsync);

        await Assertions.Expect(page.Page.Locator(".material-status")).ToContainTextAsync("Die KI ist gerade nicht verfügbar.");
        await Assertions.Expect(page.Page.Locator(".material-progress")).ToHaveTextAsync("0 von 2 fertig");
        var items = page.Page.Locator(".material-list > li");
        await Assertions.Expect(items.Nth(0)).ToContainTextAsync("Wartet auf die KI");
        await Assertions.Expect(items.Nth(1)).ToContainTextAsync("Fragen werden erstellt");
        await Assertions.Expect(items.Nth(2)).ToBeVisibleAsync();

        await AssertNoSidewaysScrollAsync(page.Page);
        await AxeScan.AssertNoViolationsAsync(page.Page, $"/themen with several analyses at {width} px");
    }

    internal static Task AnswerSeveralAnalysesAsync(IPage browser)
    {
        static object Running(int number, string status, string? step, bool waitsForAi = false) => new
        {
            id = Guid.NewGuid(),
            title = $"Mitschrift {number} {Material.LongWord}",
            status,
            failureReason = status == "Failed" ? "Das Material enthält keinen Text zum Lernen." : null,
            createdAt = new DateTime(2026, 12, 26, 9, 10 - number, 0, DateTimeKind.Utc),
            learningGoalId = Material.GoalId,
            step,
            waitsForAi,
        };
        object newest = Running(1, "Analyzing", "topics", waitsForAi: true);
        object second = Running(2, "Analyzing", "questions");
        return Material.AnswerAsync(browser, documents: [new[] { newest, second, Running(3, "Failed", null) }], topics: [Array.Empty<object>()]);
    }

    // The hint after a failed analysis is in the red pen colors.
    [Theory]
    [InlineData(WebShell.PhoneWidth)]
    [InlineData(WebShell.DesktopWidth)]
    public async Task FailedAnalysis_HasNoViolations(int width)
    {
        await using var page = await shell.OpenSignedInAsync("/themen", width, prepare: browser =>
            Material.AnswerAsync(
                browser,
                documents: [new[] { Material.Document("Failed", "Die Analyse ist gerade nicht möglich. Versuch es gleich noch einmal.") }],
                topics: [Array.Empty<object>()]));
        await Assertions.Expect(page.Page.Locator(".material-status")).ToContainTextAsync("hat nicht geklappt");
        await Assertions.Expect(page.Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Erneut analysieren", Exact = true })).ToBeVisibleAsync();

        await AssertNoSidewaysScrollAsync(page.Page);
        await AxeScan.AssertNoViolationsAsync(page.Page, $"/themen with a failed analysis at {width} px");
    }

    // #285 AC1, AC2, AC5: the list reads on a phone, its retry is big enough and works by keyboard
    [Fact]
    public async Task MaterialList_OnAPhone_RetriesAnOlderDocument_ByKeyboard()
    {
        var olderId = Guid.Parse("7c1d2e3f-4a5b-4c6d-8e7f-9a0b1c2d3e02");
        object Older(string status, string? reason = null) => new
        {
            id = olderId,
            title = $"Mitschrift {Material.LongWord}",
            status,
            failureReason = reason,
            createdAt = new DateTime(2026, 11, 10, 9, 0, 0, DateTimeKind.Utc),
            source = "File",
            format = "Docx",
        };
        var retried = new List<string>();
        await using var page = await shell.OpenSignedInAsync("/themen", WebShell.PhoneWidth, prepare: async browser =>
        {
            await Material.AnswerAsync(
                browser,
                documents:
                [
                    new[] { Material.Document("Ready"), Older("Failed", "Die KI war gerade nicht erreichbar.") },
                    new[] { Material.Document("Ready"), Older("Analyzing") },
                    new[] { Material.Document("Ready"), Older("Ready") },
                ],
                topics: [Material.Topics]);
            await Material.AnswerRetryAsync(browser, Older("Uploaded"), retried);
        });
        var items = page.Page.Locator(".material-list > li");
        await Assertions.Expect(items).ToHaveCountAsync(2);
        await Assertions.Expect(items.Nth(0)).ToContainTextAsync("Eingefügter Text");
        await Assertions.Expect(items.Nth(1)).ToContainTextAsync("Word-Dokument");
        await Assertions.Expect(items.Nth(1)).ToContainTextAsync("Fehlgeschlagen");
        await Assertions.Expect(items.Nth(1)).ToContainTextAsync("Die KI war gerade nicht erreichbar.");
        var retry = items.Nth(1).Locator("button.material-retry");
        await Assertions.Expect(retry).ToHaveAccessibleNameAsync($"Erneut analysieren: Mitschrift {Material.LongWord}");
        await AssertLargeEnoughAsync(retry);
        await AssertNoSidewaysScrollAsync(page.Page);
        await AxeScan.AssertNoViolationsAsync(page.Page, "/themen with a list of material");

        await retry.FocusAsync();
        await page.Page.Keyboard.PressAsync("Enter");

        await Assertions.Expect(items.Nth(1)).ToContainTextAsync("Bereit", new LocatorAssertionsToContainTextOptions { Timeout = 15_000 });
        await Assertions.Expect(retry).ToHaveCountAsync(0);
        Assert.Equal([olderId.ToString()], retried);
    }

    // #307: Content's 429 says why in its title. The alert of the form shows the sentence, the text stays for later.
    [Fact]
    public async Task PasteAtALimit_OnAPhone_SaysWhy_AndKeepsTheText()
    {
        const string sentence = "Das KI-Kontingent für diesen Monat ist aufgebraucht. Versuch es im nächsten Monat noch einmal.";
        await using var page = await shell.OpenSignedInAsync("/themen", WebShell.PhoneWidth, prepare: async browser =>
        {
            await Material.AnswerAsync(browser, documents: [Array.Empty<object>()], topics: [Array.Empty<object>()]);
            await browser.RouteAsync("**/api/content/documents", route => route.Request.Method == "POST"
                ? route.FulfillAsync(new RouteFulfillOptions
                {
                    Status = 429,
                    ContentType = "application/problem+json",
                    Body = $$"""{"status":429,"title":"{{sentence}}","traceId":"4bf92f3577b34da6a3ce929d0e0e4736"}""",
                })
                : route.FallbackAsync());
        });
        var text = page.Page.GetByLabel("Text", new PageGetByLabelOptions { Exact = true });
        await Assertions.Expect(page.Page.Locator(".material-status")).ToContainTextAsync("Zu diesem Lernziel gibt es noch kein Material.");

        await Material.ConfirmAsync(page.Page);
        await text.FillAsync("Die Photosynthese wandelt Lichtenergie in chemische Energie um.");
        await page.Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Themen erkennen" }).ClickAsync();

        var alert = page.Page.Locator(".paste-status[role=alert]");
        await Assertions.Expect(alert.Locator("p")).ToHaveTextAsync(sentence);
        await Assertions.Expect(page.Page.Locator(".request-id")).ToHaveCountAsync(0);
        await Assertions.Expect(text).ToHaveValueAsync("Die Photosynthese wandelt Lichtenergie in chemische Energie um.");
        await AssertNoSidewaysScrollAsync(page.Page);
        await AxeScan.AssertNoViolationsAsync(page.Page, $"/themen at a limit at {WebShell.PhoneWidth} px");
    }

    // #307: what is left of today's pages stands at the upload field and is read out with it.
    [Fact]
    public async Task Upload_OnAPhone_ShowsThePagesLeftForToday()
    {
        await using var page = await shell.OpenSignedInAsync("/themen", WebShell.PhoneWidth, prepare: async browser =>
        {
            await Material.AnswerAsync(browser, documents: [Array.Empty<object>()], topics: [Array.Empty<object>()]);
            await browser.RouteAsync("**/api/content/quota", route => route.FulfillAsync(new RouteFulfillOptions
            {
                ContentType = "application/json",
                Body = """{"pagesLeftToday":42,"pagesPerDay":200,"generationsLeftToday":20,"generationsPerDay":20,"resetsAt":"2026-11-16T03:00:00Z"}""",
            }));
        });

        await page.Page.GetByRole(AriaRole.Radio, new PageGetByRoleOptions { Name = "Datei hochladen" }).CheckAsync();
        await Assertions.Expect(page.Page.Locator("#upload-quota")).ToHaveTextAsync("Heute sind noch 42 von 200 Seiten frei.");
        await Assertions.Expect(page.Page.Locator("#upload-file")).ToHaveAccessibleDescriptionAsync(new Regex("^Heute sind noch 42 von 200 Seiten frei\\."));
        await AssertNoSidewaysScrollAsync(page.Page);
        await AxeScan.AssertNoViolationsAsync(page.Page, $"/themen with the pages left at {WebShell.PhoneWidth} px");
    }

    private static async Task AssertLargeEnoughAsync(ILocator target)
    {
        var box = await target.BoundingBoxAsync();
        Assert.NotNull(box);
        Assert.True(box.Height >= SmallestTarget, $"The target is {box.Height} px high.");
        Assert.True(box.Width >= SmallestTarget, $"The target is {box.Width} px wide.");
    }

    private static async Task AssertNoSidewaysScrollAsync(IPage page)
    {
        var overflow = await page.EvaluateAsync<int>("() => document.documentElement.scrollWidth - document.documentElement.clientWidth");
        Assert.True(overflow <= 0, $"The page scrolls {overflow} px sideways.");
    }
}