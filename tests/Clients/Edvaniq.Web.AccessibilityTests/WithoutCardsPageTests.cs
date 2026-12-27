using System.Collections.Concurrent;

using Microsoft.Playwright;

namespace Edvaniq.Web.AccessibilityTests;

// #384: Home and runner get by without Flashcards
public sealed class WithoutCardsPageTests(WebShell shell)
{
    [Theory]
    [InlineData(1, "Schritt 1 von 3: Neues Thema")]
    [InlineData(3, "Schritt 1 von 2: Quiz")]
    public async Task HomeAndSession_GetByWithoutCards(int done, string firstStep)
    {
        ConcurrentQueue<string> asked = [];
        ConcurrentQueue<string> failed = [];
        await using var shown = await shell.OpenSignedInAsync("/", WebShell.PhoneWidth, prepare: async browser =>
        {
            browser.Request += (_, request) => asked.Enqueue(request.Url);
            browser.Response += (_, response) =>
            {
                if (response.Status >= 400)
                {
                    failed.Enqueue($"{response.Status} {response.Url}");
                }
            };
            await Material.AnswerPlanAsync(browser, Material.Plan(done: done));
            await Material.AnswerSessionAsync(browser, [], []);
            await DueCardsPageTests.AnswerWeaknessAsync(browser);
            await DueCardsPageTests.FailAsync(browser);
        });
        var page = shown.Page;
        var learn = page.Locator(".learn-now-button");
        await Assertions.Expect(learn).ToBeVisibleAsync();
        await Assertions.Expect(page.Locator(".due-cards-status")).ToContainTextAsync("Nicht geladen.");
        await Assertions.Expect(page.Locator(".plan-block")).ToHaveCountAsync(3);
        await HomeNumbersPageTests.OpenNumbersAsync(page);
        await Assertions.Expect(page.Locator(".weakness-link")).ToHaveTextAsync("Photosynthese");
        await Assertions.Expect(page.Locator(".notice-error")).ToHaveCountAsync(0);
        Assert.Contains(asked, url => url.EndsWith("/api/planning/plan/today", StringComparison.Ordinal));
        Assert.All(failed, call => Assert.Contains("/api/flashcards/", call, StringComparison.Ordinal));
        asked.Clear();
        failed.Clear();

        await learn.ClickAsync();
        await Assertions.Expect(page.Locator("#runner-heading")).ToHaveTextAsync(firstStep);
        Assert.DoesNotContain("Wiederholung", await page.Locator(".runner-steps").InnerTextAsync(), StringComparison.Ordinal);
        await AssertNoCardsAsync(page);

        if (done == 1)
        {
            await page.Locator(".unit-actions button").ClickAsync();
            await AnswerAsync(page);
            await page.Locator(".runner-go-on").ClickAsync();
        }

        await AnswerAsync(page);
        await AnswerAsync(page);
        await AssertNoCardsAsync(page);
        await page.Locator(".runner-go-on").ClickAsync();
        await Assertions.Expect(page.Locator(".session-result-title")).ToBeVisibleAsync();
        await AssertNoCardsAsync(page);

        var calls = asked.Select(url => new Uri(url).PathAndQuery).Where(path => path.StartsWith("/api/", StringComparison.Ordinal)).ToList();
        Assert.Contains($"/api/planning/sessions/{Material.SessionId}/complete", calls);
        Assert.DoesNotContain(calls, path => path.Contains("card", StringComparison.OrdinalIgnoreCase));
        Assert.Empty(failed);
    }

    private static async Task AnswerAsync(IPage page)
    {
        await page.Locator("label[for=option-0]").ClickAsync();
        await page.Locator("button[type=submit]").ClickAsync();
        await page.Locator(".quiz-feedback ~ .quiz-actions button").ClickAsync();
    }

    private static async Task AssertNoCardsAsync(IPage page)
    {
        var lines = (await page.Locator("main").InnerTextAsync()).Split('\n', StringSplitOptions.TrimEntries);
        Assert.DoesNotContain(lines, line => line.Contains("karte", StringComparison.OrdinalIgnoreCase));
        await Assertions.Expect(page.Locator(".notice-error")).ToHaveCountAsync(0);
    }
}