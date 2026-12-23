using Edvaniq.Client.TestData;

using Microsoft.Playwright;

namespace Edvaniq.Web.AccessibilityTests;

// #316: goal and topic names in plan, week, goal list and assistant show as text, also in labels
public sealed class PlainTextPlanPageTests(WebShell shell)
{
    // names stop at 80 characters, one payload per goal
    public static object[] Goals =>
    [
        .. HostileText.Payloads.Select((text, index) => new
        {
            id = PlainText.Id(200 + index), kind = "FreeLearning", name = text, examType = (string?)null, examDate = (string?)null,
            level = (string?)null, outputLanguage = "de", goal = text, createdAt = DateTime.UnixEpoch, inPlan = true,
        }),
    ];

    // today's plan with learn links, mastery and the learn now button
    [Fact]
    public async Task Home_ShowsTopicNamesAsText()
    {
        var watch = new PlainText.Watch();
        await using var page = await shell.OpenSignedInAsync("/", WebShell.DesktopWidth, prepare: async browser =>
        {
            watch.On(browser);
            await Material.AnswerPlanAsync(browser, Goals, Material.Document("Ready"), Material.Plan());
            await Material.AnswerAsync(browser, documents: [new[] { Material.Document("Ready") }], topics: [PlainText.Topics]);
            await Material.AnswerMasteryAsync(browser, () => true);
        }, reloading: watch.Reset);

        var topics = page.Page.Locator(".plan-topic");
        await Assertions.Expect(topics).ToHaveCountAsync(3);
        await Assertions.Expect(topics).ToHaveTextAsync([PlainText.All, PlainText.All, PlainText.All]);
        await Assertions.Expect(page.Page.Locator(".learn-link").First).ToHaveTextAsync($"Lernen zu „{PlainText.All}“");
        await Assertions.Expect(page.Page.Locator(".learn-now-button")).ToContainTextAsync(PlainText.All);
        await PlainText.AssertNothingRanAsync(page, watch, "main");
    }

    [Fact]
    public async Task Week_ShowsTopicNamesAsText()
    {
        var watch = new PlainText.Watch();
        await using var page = await shell.OpenSignedInAsync("/plan", WebShell.DesktopWidth, prepare: async browser =>
        {
            watch.On(browser);
            await Material.AnswerWeekAsync(browser, Material.Week());
            await Material.AnswerAsync(browser, documents: [new[] { Material.Document("Ready") }], topics: [PlainText.Topics]);
        }, reloading: watch.Reset);

        await Assertions.Expect(page.Page.Locator("main")).ToContainTextAsync(PlainText.All);
        await PlainText.AssertNothingRanAsync(page, watch, "main");
    }

    // names in headings and link labels, attribute payloads must not break out
    [Fact]
    public async Task GoalList_ShowsNamesAsText_AlsoInLabels()
    {
        var watch = new PlainText.Watch();
        await using var page = await shell.OpenSignedInAsync("/lernziele", WebShell.DesktopWidth, prepare: async browser =>
        {
            watch.On(browser);
            await Material.AnswerGoalListAsync(browser, Goals);
        }, reloading: watch.Reset);

        await Assertions.Expect(page.Page.Locator(".goal-card h2")).ToHaveTextAsync(HostileText.Payloads);
        var labels = await page.Page.Locator("a.goal-material").EvaluateAllAsync<string[]>("links => links.map(link => link.getAttribute('aria-label'))");
        Assert.Equal(HostileText.Payloads.SelectMany(text => new[] { $"Material und Themen: {text}", $"Themenverzeichnis: {text}", $"Bearbeiten: {text}" }), labels);
        await PlainText.AssertNothingRanAsync(page, watch, "main");
    }

    // typed by the user and shown back in the summary before saving
    [Fact]
    public async Task GoalWizard_ShowsTypedMarkupAsText()
    {
        var watch = new PlainText.Watch();
        var payloads = HostileText.Payloads;
        await using var page = await shell.OpenSignedInAsync("/lernziele/neu", WebShell.DesktopWidth, prepare: async browser =>
        {
            watch.On(browser);
            await Material.AnswerGoalsAsync(browser, []);
        }, reloading: watch.Reset);
        var next = page.Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Weiter", Exact = true });

        await page.Page.Locator("#goal-kind-FreeLearning").CheckAsync();
        await next.ClickAsync();
        await page.Page.Locator("#goal-name").FillAsync(payloads[1]);
        await page.Page.Locator("#goal-goal").FillAsync(payloads[6] + " " + payloads[7]);
        await next.ClickAsync();
        await Assertions.Expect(page.Page.Locator("#goal-level")).ToBeVisibleAsync();
        await next.ClickAsync();
        await page.Page.Locator("#goal-topic-1").FillAsync(payloads[0]);
        await page.Page.Locator(".goal-more").ClickAsync();
        await page.Page.Locator("#goal-topic-2").FillAsync(payloads[4]);
        await next.ClickAsync();

        var summary = page.Page.Locator(".goal-summary");
        await Assertions.Expect(summary).ToContainTextAsync(payloads[1]);
        await Assertions.Expect(summary).ToContainTextAsync(payloads[6] + " " + payloads[7]);
        await Assertions.Expect(summary.Locator(".goal-topics li")).ToHaveTextAsync([payloads[0], payloads[4]]);
        await PlainText.AssertNothingRanAsync(page, watch, "main");
    }
}