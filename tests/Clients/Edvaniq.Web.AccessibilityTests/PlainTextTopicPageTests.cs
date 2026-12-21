using Edvaniq.Client.TestData;

using Microsoft.Playwright;

namespace Edvaniq.Web.AccessibilityTests;

// #316: AI text about a topic and the user's own document show as text and run nothing
public sealed class PlainTextTopicPageTests(WebShell shell)
{
    private static readonly Guid Section = Guid.Parse("4d5e6f7a-8b9c-4d0e-1f2a-3b4c5d6e7f81");

    // own document id, no other test's gateway answer gets in the way
    private static readonly Guid FileDocument = Guid.Parse("0b6f7a1e-6a5d-4a8e-9a11-2b9f1c3d4e16");

    [Fact]
    public async Task TopicDirectory_ShowsMarkupAsText()
    {
        var watch = new PlainText.Watch();
        await using var page = await shell.OpenSignedInAsync("/themen/verzeichnis", WebShell.DesktopWidth, prepare: async browser =>
        {
            watch.On(browser);
            await Material.AnswerAsync(browser, documents: [new[] { Material.Document("Ready", title: PlainText.All) }], topics: [PlainText.Topics]);
            await Material.AnswerGoalListAsync(browser, PlainTextPlanPageTests.Goals);
            await browser.RouteAsync("**/api/knowledge/topics/*/terms", route => PlainText.FulfillAsync(route, new[]
            {
                new { term = PlainText.All, definition = PlainText.All, documentId = Material.DocumentId, sectionId = Section },
            }));
            await browser.RouteAsync("**/api/knowledge/topics/*/sections", route => PlainText.FulfillAsync(route, new[]
            {
                new { documentId = Material.DocumentId, sectionId = Section },
            }));
            await browser.RouteAsync("**/api/content/documents/*/sections", route => PlainText.FulfillAsync(route, new[]
            {
                new { sectionId = Section, position = 0 },
            }));
        }, reloading: watch.Reset);

        var topic = page.Page.Locator("button.disclosure").First;
        await Assertions.Expect(topic).ToHaveTextAsync(PlainText.All);
        await topic.ClickAsync();

        var panel = page.Page.Locator($"#{await topic.GetAttributeAsync("aria-controls")}");
        await Assertions.Expect(panel.Locator("dt")).ToHaveTextAsync(PlainText.All);
        await Assertions.Expect(panel.Locator("dd")).ToHaveTextAsync(PlainText.All);
        await Assertions.Expect(panel.Locator(".topic-source-title")).ToHaveTextAsync(PlainText.All);
        await PlainText.AssertNothingRanAsync(page, watch, "main");
    }

    // AC2: AI summary with hostile Markdown
    [Fact]
    public async Task Summary_ShowsMarkupAsText()
    {
        var watch = new PlainText.Watch();
        var text = string.Join("\n\n", HostileText.Payloads.Concat(HostileText.MarkdownPayloads));
        await using var page = await shell.OpenSignedInAsync($"/themen/{Material.TopicId}/zusammenfassung", WebShell.DesktopWidth, prepare: async browser =>
        {
            watch.On(browser);
            await Material.AnswerAsync(browser, documents: [new[] { Material.Document("Ready") }], topics: [PlainText.Topics]);
            await browser.RouteAsync(new System.Text.RegularExpressions.Regex("/api/content/topics/[^/]+/summaries/[a-z]+$"), route =>
                PlainText.FulfillAsync(route, new
                {
                    topicId = Material.TopicId,
                    length = route.Request.Url[(route.Request.Url.LastIndexOf('/') + 1)..],
                    status = "ready",
                    text,
                    failureCode = (string?)null,
                    aiGenerated = true,
                    createdAt = new DateTime(2026, 11, 15, 9, 0, 0, DateTimeKind.Utc),
                    sources = Array.Empty<object>(),
                }));
        }, reloading: watch.Reset);

        var summary = page.Page.Locator(".summary-text");
        await Assertions.Expect(summary).ToContainTextAsync("<script>window.__xss = 1</script>");
        await Assertions.Expect(summary).ToContainTextAsync("Hier klicken");
        await Assertions.Expect(page.Page.Locator("h1")).ToContainTextAsync(PlainText.All);
        await PlainText.AssertNothingRanAsync(page, watch, "main");
        Assert.Equal(0, await summary.Locator("a, img, svg, b, [onclick], [onmouseover]").CountAsync());
    }

    // passage of the user's original text, opened after an answer
    [Fact]
    public async Task OriginalPassage_ShowsMarkupAsText()
    {
        var watch = new PlainText.Watch();
        var before = "Davor. ";
        await using var page = await shell.OpenSignedInAsync($"/themen/{Material.TopicId}/ueben", WebShell.DesktopWidth, prepare: async browser =>
        {
            watch.On(browser);
            await Material.AnswerAsync(browser, documents: [new[] { Material.Document("Ready", title: PlainText.All) }], topics: [PlainText.Topics]);
            await browser.RouteAsync("**/api/assessment/attempts", route => PlainText.FulfillAsync(route, new
            {
                id = Material.AttemptId,
                topicId = Material.TopicId,
                questionId = Guid.NewGuid(),
                type = "singleChoice",
                text = "Wo läuft die Lichtreaktion ab?",
                options = new[] { "Im Zellkern", "In den Thylakoiden" },
                difficulty = 1,
                source = new { documentId = Material.DocumentId, sectionId = Section, model = "m", promptVersion = "questions-3" },
            }, 201));
            await browser.RouteAsync("**/api/assessment/attempts/*/answer", route => PlainText.FulfillAsync(route, new
            {
                id = Material.AttemptId,
                topicId = Material.TopicId,
                questionId = Guid.NewGuid(),
                type = "singleChoice",
                option = 1,
                correct = true,
                answer = 1,
                answers = new[] { 1 },
                explanation = "So steht es im Skript.",
                responseTimeMs = 1000,
                answeredAt = DateTime.UtcNow,
            }));
            await browser.RouteAsync($"**/api/content/sections/{Section}/original", route => PlainText.FulfillAsync(route, new
            {
                documentId = Material.DocumentId,
                sectionId = Section,
                title = PlainText.All,
                format = (string?)null,
                hasFile = false,
                text = before + PlainText.All + " Danach.",
                start = before.Length,
                length = PlainText.All.Length,
                truncatedBefore = false,
                truncatedAfter = false,
                position = 0,
            }));
        }, reloading: watch.Reset);

        await page.Page.Locator("label[for=option-1]").ClickAsync();
        await page.Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Antwort prüfen" }).ClickAsync();
        await page.Page.Locator(".source button").First.ClickAsync();

        await Assertions.Expect(page.Page.Locator(".source-window mark")).ToHaveTextAsync(PlainText.All);
        await PlainText.AssertNothingRanAsync(page, watch, "main");
    }

    // original file opened directly, the web host's strict policy keeps even HTML dead
    [Fact]
    public async Task OriginalFile_RunsNothing_EvenAsHtml()
    {
        var html = "<!DOCTYPE html><html><body>" + string.Concat(HostileText.Payloads) + "</body></html>";
        shell.ServeAsIs($"/content/documents/{FileDocument}/file", "text/html", html);
        var watch = new PlainText.Watch();
        await using var page = await shell.OpenSignedInAsync("/themen", WebShell.DesktopWidth, prepare: async browser =>
        {
            watch.On(browser);
            await Material.AnswerAsync(browser, documents: [new[] { Material.Document("Ready") }], topics: [Material.Topics]);
        }, reloading: watch.Reset);

        var response = await page.Page.GotoAsync(new Uri(new Uri(page.Page.Url), $"/api/content/documents/{FileDocument}/file").ToString());

        Assert.NotNull(response);
        Assert.Equal(200, response.Status);
        Assert.StartsWith("default-src 'none'", (await response.AllHeadersAsync())["content-security-policy"], StringComparison.Ordinal);
        await page.Page.WaitForLoadStateAsync(LoadState.Load);
        Assert.Equal("undefined", await page.Page.EvaluateAsync<string>("() => typeof window.__xss"));
        Assert.Empty(watch.Dialogs);
    }
}