using Edvaniq.Client.TestData;

using Microsoft.Playwright;

namespace Edvaniq.Web.AccessibilityTests;

// #359: hostile HTML and Markdown on the pages that show a quiz or a unit on their own
public sealed class PlainTextContentPageTests(WebShell shell)
{
    private static readonly Guid Attempt = Guid.Parse("5d6e7f80-9a0b-4c1d-8e2f-3a4b5c6d7e21");

    private static string[] Attacks => [.. HostileText.Payloads, .. HostileText.MarkdownPayloads];

    private static string Text => string.Join("\n\n", Attacks);

    // several right answers list them all again below the question
    [Fact]
    public async Task BlockQuiz_RunsNothing_InQuestionOptionsSolutionsAndExplanation()
    {
        var watch = new PlainText.Watch();
        await using var page = await shell.OpenSignedInAsync($"/themen/{Material.TopicId}/quiz/{Material.BlockId}", WebShell.DesktopWidth, prepare: async browser =>
        {
            watch.On(browser);
            await Material.AnswerAsync(browser, documents: [new[] { Material.Document("Ready") }], topics: [PlainText.Topics]);
            await browser.RouteAsync("**/api/assessment/quizzes", route => PlainText.FulfillAsync(route, new
            {
                id = Guid.NewGuid(),
                blockId = Material.BlockId,
                topicId = Material.TopicId,
                questions = new[] { Question() },
                poolTooSmall = false,
            }));
            await AnswerAllRightAsync(browser);
        }, reloading: watch.Reset);

        await AssertQuestionAsync(page, watch);
    }

    [Fact]
    public async Task Unit_RunsNothing_InSummaryAndCheckQuestion()
    {
        var watch = new PlainText.Watch();
        await using var page = await shell.OpenSignedInAsync($"/themen/{Material.TopicId}/einheit", WebShell.DesktopWidth, prepare: async browser =>
        {
            watch.On(browser);
            await Material.AnswerAsync(browser, documents: [new[] { Material.Document("Ready") }], topics: [PlainText.Topics]);
            await browser.RouteAsync("**/api/content/topics/*/summaries/standard", route => PlainText.FulfillAsync(route, new
            {
                topicId = Material.TopicId,
                length = "standard",
                status = "ready",
                text = Text,
                failureCode = (string?)null,
                aiGenerated = true,
                createdAt = new DateTime(2026, 12, 22, 9, 0, 0, DateTimeKind.Utc),
                sources = Array.Empty<object>(),
            }));
            await browser.RouteAsync("**/api/assessment/check-questions", route => PlainText.FulfillAsync(route, new
            {
                topicId = Material.TopicId,
                status = "ready",
                questions = new[] { Question() },
            }));
            await AnswerAllRightAsync(browser);
        }, reloading: watch.Reset);

        var summary = page.Page.Locator(".summary-text .markdown");
        await Assertions.Expect(summary).ToContainTextAsync(HostileText.Payloads[0]);
        await Assertions.Expect(summary).ToContainTextAsync("Hier klicken");
        await PlainText.AssertNothingRanAsync(page, watch, "main");
        await page.Page.Locator(".unit-actions button").ClickAsync();
        await AssertQuestionAsync(page, watch);
    }

    private static async Task AssertQuestionAsync(ShellPage page, PlainText.Watch watch)
    {
        await Assertions.Expect(page.Page.Locator("legend")).ToContainTextAsync(HostileText.Payloads[0]);
        await Assertions.Expect(page.Page.Locator(".quiz-option-text")).ToHaveCountAsync(Attacks.Length);
        await page.Page.Locator("label[for=option-0]").ClickAsync();
        await page.Page.Locator("button[type=submit]").ClickAsync();

        await Assertions.Expect(page.Page.Locator(".quiz-right-list li")).ToHaveCountAsync(Attacks.Length);
        await Assertions.Expect(page.Page.Locator(".quiz-right-list li").First).ToHaveTextAsync(HostileText.Payloads[0]);
        await Assertions.Expect(page.Page.Locator(".quiz-explanation .markdown")).ToContainTextAsync(HostileText.Payloads[0]);
        await PlainText.AssertNothingRanAsync(page, watch, "main");
    }

    private static object Question() => new
    {
        id = Attempt,
        topicId = Material.TopicId,
        questionId = Guid.NewGuid(),
        type = "multipleChoice",
        text = Text,
        options = Attacks,
        difficulty = 1,
        answered = false,
        correct = (bool?)null,
    };

    private static Task AnswerAllRightAsync(IPage browser) =>
        browser.RouteAsync("**/api/assessment/attempts/*/answer", route => PlainText.FulfillAsync(route, new
        {
            id = Attempt,
            topicId = Material.TopicId,
            questionId = Guid.NewGuid(),
            type = "multipleChoice",
            option = (int?)null,
            options = new[] { 0 },
            revealed = false,
            correct = false,
            answer = 0,
            answers = Enumerable.Range(0, Attacks.Length),
            explanation = Text,
            responseTimeMs = 1000,
            answeredAt = DateTime.UtcNow,
        }));
}