using Edvaniq.Client.TestData;

using Microsoft.Playwright;

namespace Edvaniq.Web.AccessibilityTests;

// Markup in text from the user or the AI, in the real browser: it shows as the characters it is, nothing of it runs,
// no element of it turns up and the browser logs no error because of it.
public sealed class PlainTextPageTests(WebShell shell)
{
    private static readonly Guid AttemptId = Guid.Parse("8c9d0e1f-2a3b-4c4d-9e5f-6a7b8c9d0e1f");

    [Fact]
    public async Task TopicsPage_ShowsMarkupAsText()
    {
        var watch = new PlainText.Watch();
        await using var page = await shell.OpenSignedInAsync("/themen", WebShell.DesktopWidth, prepare: async browser =>
        {
            watch.On(browser);
            object[] topics = [.. HostileText.Payloads.Select((text, index) => new
            {
                id = PlainText.Id(index),
                learningGoalId = Material.GoalId,
                name = text,
                documentId = Material.DocumentId,
                position = index,
                subtopics = new[] { new { id = PlainText.Id(100 + index), name = text, documentId = Material.DocumentId, position = 100 + index } },
            })];
            await Material.AnswerAsync(browser, documents: [new[] { Material.Document("Failed", PlainText.All, title: PlainText.All) }], topics: [topics]);
        }, reloading: watch.Reset);

        var list = page.Page.Locator(".topic-list");
        await Assertions.Expect(page.Page.Locator(".material-status")).ToContainTextAsync($"Die Analyse von „{PlainText.All}“ hat nicht geklappt.");
        foreach (var text in HostileText.Payloads)
        {
            await Assertions.Expect(list).ToContainTextAsync(text);
        }

        await Assertions.Expect(page.Page.Locator(".material-item-title")).ToHaveTextAsync(PlainText.All);
        await Assertions.Expect(page.Page.Locator(".material-retry")).ToHaveAttributeAsync("aria-label", new System.Text.RegularExpressions.Regex(
            System.Text.RegularExpressions.Regex.Escape(PlainText.All) + "$"));
        await PlainText.AssertNothingRanAsync(page, watch, ".material-status .notice-body, .material-list, .topic-list");
    }

    [Fact]
    public async Task QuizPage_ShowsMarkupAsText()
    {
        var watch = new PlainText.Watch();
        await using var page = await shell.OpenSignedInAsync($"/themen/{Material.TopicId}/ueben", WebShell.DesktopWidth, prepare: async browser =>
        {
            watch.On(browser);
            await Material.AnswerAsync(browser, documents: [Array.Empty<object>()], topics:
                [new[] { new { id = Material.TopicId, learningGoalId = Material.GoalId, name = PlainText.All, documentId = Material.DocumentId, position = 0, subtopics = Array.Empty<object>() } }]);
            await browser.RouteAsync("**/api/assessment/attempts", route => PlainText.FulfillAsync(route, new
            {
                id = AttemptId,
                topicId = Material.TopicId,
                questionId = Guid.NewGuid(),
                text = PlainText.All,
                options = HostileText.Payloads,
                difficulty = 1,
            }, 201));
            await browser.RouteAsync("**/api/assessment/attempts/*/answer", route => PlainText.FulfillAsync(route, new
            {
                id = AttemptId,
                topicId = Material.TopicId,
                questionId = Guid.NewGuid(),
                option = 0,
                correct = false,
                answer = 1,
                explanation = PlainText.All,
                responseTimeMs = 1000,
                answeredAt = DateTime.UtcNow,
            }));
        }, reloading: watch.Reset);

        await Assertions.Expect(page.Page.Locator("legend")).ToHaveTextAsync(PlainText.All);
        await Assertions.Expect(page.Page.Locator("h1")).ToHaveTextAsync($"Frage zu „{PlainText.All}“");
        await page.Page.Locator("label[for=option-0]").ClickAsync();
        await page.Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Antwort prüfen" }).ClickAsync();

        var feedback = page.Page.Locator(".quiz-feedback");
        await Assertions.Expect(feedback).ToContainTextAsync($"Richtige Antwort: {HostileText.Payloads[1]}");
        await Assertions.Expect(feedback.Locator(".quiz-explanation .markdown")).ToHaveTextAsync(PlainText.All);
        Assert.Equal(HostileText.Payloads, await page.Page.Locator(".quiz-option-text").AllTextContentsAsync());

        await PlainText.AssertNothingRanAsync(page, watch, "h1, .quiz-form, .quiz-feedback");
    }

    // Markdown that would run script as a link, an image, raw HTML or attributes: question, options and explanation show
    // it harmless, and the only links left go to the web or to mail.
    [Fact]
    public async Task QuizPage_RunsNoMarkdownAttack()
    {
        var watch = new PlainText.Watch();
        var explanation = string.Join("\n\n", HostileText.MarkdownPayloads);
        await using var page = await shell.OpenSignedInAsync($"/themen/{Material.TopicId}/ueben", WebShell.DesktopWidth, prepare: async browser =>
        {
            watch.On(browser);
            await Material.AnswerAsync(browser, documents: [Array.Empty<object>()], topics:
                [new[] { new { id = Material.TopicId, learningGoalId = Material.GoalId, name = "Säuren", documentId = Material.DocumentId, position = 0, subtopics = Array.Empty<object>() } }]);
            await browser.RouteAsync("**/api/assessment/attempts", route => PlainText.FulfillAsync(route, new
            {
                id = AttemptId,
                topicId = Material.TopicId,
                questionId = Guid.NewGuid(),
                text = explanation,
                options = HostileText.MarkdownPayloads,
                difficulty = 1,
            }, 201));
            await browser.RouteAsync("**/api/assessment/attempts/*/answer", route => PlainText.FulfillAsync(route, new
            {
                id = AttemptId,
                topicId = Material.TopicId,
                questionId = Guid.NewGuid(),
                option = 0,
                correct = false,
                answer = 1,
                explanation,
                responseTimeMs = 1000,
                answeredAt = DateTime.UtcNow,
            }));
        }, reloading: watch.Reset);

        await Assertions.Expect(page.Page.Locator("legend")).ToContainTextAsync("Hier klicken");
        await page.Page.Locator("label[for=option-0]").ClickAsync();
        await page.Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Antwort prüfen" }).ClickAsync();

        var shown = page.Page.Locator(".quiz-explanation .markdown");
        await Assertions.Expect(shown).ToContainTextAsync("<script>window.__xss = 20</script>");
        await Assertions.Expect(shown).ToContainTextAsync("Hier klicken");
        await PlainText.AssertNothingRanAsync(page, watch, "h1, .quiz-form, .quiz-feedback");
        Assert.Equal(0, await page.Page.Locator(".quiz-form, .quiz-explanation").Locator("a, img, svg, b, div[onmouseover], [onclick]").CountAsync());
    }
}