using System.Text.Json;

using Edvaniq.Client.TestData;

using Microsoft.Playwright;

namespace Edvaniq.Web.AccessibilityTests;

// #316: AI text in a learning session and a bonus review shows as text and runs nothing
public sealed class PlainTextLearningPageTests(WebShell shell)
{
    private static readonly Guid Check = Guid.Parse("4c5d6e7f-8a9b-4c0d-8e1f-2a3b4c5d6e11");
    private static readonly Guid Asked = Guid.Parse("4c5d6e7f-8a9b-4c0d-8e1f-2a3b4c5d6e12");

    [Fact]
    public async Task Session_ShowsAiTextAsText_FromTheUnitToTheResult()
    {
        var watch = new PlainText.Watch();
        await using var page = await shell.OpenSignedInAsync($"/lernen/{Material.BlockId}", WebShell.DesktopWidth, prepare: async browser =>
        {
            watch.On(browser);
            await Material.AnswerPlanAsync(browser, Material.Plan());
            await Material.AnswerSessionAsync(browser, [], []);
            await AnswerHostileAsync(browser);
        }, reloading: watch.Reset);
        var legend = page.Page.Locator("legend");
        var next = page.Page.Locator(".quiz-feedback ~ .quiz-actions button");
        var goOn = page.Page.Locator(".runner-go-on");

        await Assertions.Expect(page.Page.Locator(".summary-text")).ToContainTextAsync("<script>window.__xss = 1</script>");
        await page.Page.Locator(".unit-actions button").ClickAsync();
        await AnswerAsync(page.Page);
        await next.ClickAsync();
        await goOn.ClickAsync();

        await Assertions.Expect(legend).ToHaveTextAsync(PlainText.All);
        await AnswerAsync(page.Page);
        await next.ClickAsync();
        await goOn.ClickAsync();

        var done = page.Page.Locator(".runner-done");
        await Assertions.Expect(done.Locator(".session-result-title")).ToBeVisibleAsync();
        await Assertions.Expect(done.Locator(".session-result-title")).Not.ToBeEmptyAsync();
        await Assertions.Expect(page.Page.Locator(".runner-home")).ToBeVisibleAsync();
        await PlainText.AssertNothingRanAsync(page, watch, "main");
    }

    [Fact]
    public async Task Bonus_ShowsAiTextAsText()
    {
        var watch = new PlainText.Watch();
        await using var page = await shell.OpenSignedInAsync("/lernen/bonus", WebShell.DesktopWidth, prepare: async browser =>
        {
            watch.On(browser);
            await Material.AnswerPlanAsync(browser, Material.Plan(done: 3));
            await Material.AnswerSessionAsync(browser, [], []);
            await AnswerHostileAsync(browser);
        }, reloading: watch.Reset);

        await Assertions.Expect(page.Page.Locator("h1")).ToHaveTextAsync("Bonus-Wiederholung");
        await Assertions.Expect(page.Page.Locator("legend")).ToHaveTextAsync(PlainText.All);
        await AnswerAsync(page.Page);
        await PlainText.AssertNothingRanAsync(page, watch, "main");
    }

    // answers with the first option and checks solution and explanation
    private static async Task AnswerAsync(IPage page)
    {
        await Assertions.Expect(page.Locator(".quiz-option-text")).ToHaveTextAsync(HostileText.Payloads);
        await page.Locator("label[for=option-0]").ClickAsync();
        await page.Locator("button[type=submit]").ClickAsync();
        var feedback = page.Locator(".quiz-feedback");
        await Assertions.Expect(feedback).ToContainTextAsync(HostileText.Payloads[1]);
        await Assertions.Expect(feedback.Locator(".quiz-explanation")).ToContainTextAsync(HostileText.Payloads[0]);
    }

    private static Guid BlockOf(IRoute route) =>
        JsonDocument.Parse(route.Request.PostData!).RootElement.TryGetProperty("blockId", out var block) ? block.GetGuid() : Material.BlockId;

    // registered last to win over the session's own answers
    private static async Task AnswerHostileAsync(IPage browser)
    {
        static object Question(Guid id) => new
        {
            id,
            topicId = Material.LightReactionId,
            questionId = Guid.NewGuid(),
            type = "singleChoice",
            text = PlainText.All,
            options = HostileText.Payloads,
            difficulty = 1,
            answered = false,
            correct = (bool?)null,
        };

        await Material.AnswerAsync(browser, documents: [new[] { Material.Document("Ready") }], topics: [PlainText.Topics]);
        await browser.RouteAsync("**/api/content/topics/*/summaries/standard", route => PlainText.FulfillAsync(route, new
        {
            topicId = Material.LightReactionId,
            length = "standard",
            status = "ready",
            text = string.Join("\n\n", HostileText.Payloads.Concat(HostileText.MarkdownPayloads)),
            failureCode = (string?)null,
            aiGenerated = true,
            createdAt = new DateTime(2026, 11, 15, 9, 0, 0, DateTimeKind.Utc),
            sources = Array.Empty<object>(),
        }));
        var made = false;
        await browser.RouteAsync("**/api/assessment/check-questions", route =>
        {
            made |= !JsonDocument.Parse(route.Request.PostData!).RootElement.TryGetProperty("startedOnly", out _);
            return PlainText.FulfillAsync(route, new
            {
                topicId = Material.LightReactionId,
                status = made ? "ready" : "notStarted",
                questions = made ? new[] { Question(Check) } : [],
            });
        });
        await browser.RouteAsync("**/api/assessment/quizzes", route => PlainText.FulfillAsync(route, new
        {
            id = Guid.NewGuid(),
            blockId = BlockOf(route),
            topicId = Material.LightReactionId,
            questions = new[] { Question(Asked) },
            poolTooSmall = false,
        }));
        await browser.RouteAsync("**/api/assessment/attempts/*/answer", route => PlainText.FulfillAsync(route, new
        {
            id = Guid.Parse(route.Request.Url.Split('/')[^2]),
            topicId = Material.LightReactionId,
            questionId = Guid.NewGuid(),
            option = 0,
            revealed = false,
            correct = false,
            answer = 1,
            answers = new[] { 1 },
            explanation = string.Join("\n\n", HostileText.Payloads),
            responseTimeMs = 1000,
            answeredAt = DateTime.UtcNow,
        }));
    }
}