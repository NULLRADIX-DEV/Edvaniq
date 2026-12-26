using System.Text.Json;

using Microsoft.Playwright;

namespace Edvaniq.Web.AccessibilityTests;

// #443: learning cards on a small phone with the keyboard only, each state passes axe-core
public sealed class LearnCardsPageTests(WebShell shell)
{
    public const string Path = "/karten/lernen";

    private const int SmallestPhone = 320;

    // WCAG 2.5.5 asks for 44 CSS pixels.
    private const float SmallestTarget = 44;

    private const string FirstBack = "In der Thylakoidmembran.";

    // Two cards the first times, nothing due after that. The first ratings can fail.
    internal static async Task AnswerCardsAsync(IPage page, List<string>? sent = null, int failures = 0, int rounds = 1)
    {
        sent ??= [];
        var asked = 0;
        await Material.AnswerAsync(page, documents: [new[] { Material.Document("Ready") }], topics: [Material.Topics]);
        await page.RouteAsync("**/api/flashcards/cards/today*", route => FulfillAsync(route, new
        {
            cards = asked++ < rounds ? new[] { Card(1, "Wo läuft die Lichtreaktion ab?", FirstBack), Card(2, Material.LongWord, Material.LongWord) } : [],
            remainingDue = 0,
            newCardLimitReached = false,
            masteryAvailable = true,
        }));
        await AnswerCountsAsync(page, new { topicId = Material.TopicId, cards = 2, suspended = 0, mistakes = 0 });
        await page.RouteAsync("**/api/flashcards/cards/*/reviews", route =>
        {
            sent.Add(route.Request.PostData!);
            if (sent.Count <= failures)
            {
                return route.AbortAsync();
            }

            var review = JsonDocument.Parse(route.Request.PostData!).RootElement;
            var number = review.GetProperty("number").GetInt32();
            return FulfillAsync(route, new { number, rating = review.GetProperty("rating").GetString(), nextReviewNumber = number + 1 });
        });
    }

    [Fact]
    public async Task Round_ByKeyboard_WithALostConnection()
    {
        var sent = new List<string>();
        await using var open = await shell.OpenSignedInAsync(Path, SmallestPhone, prepare: browser => AnswerCardsAsync(browser, sent, failures: 1));
        var page = open.Page;
        var reveal = page.Locator(".card-reveal");
        await Assertions.Expect(reveal).ToBeVisibleAsync();
        Assert.DoesNotContain(FirstBack, await page.ContentAsync(), StringComparison.Ordinal);
        await AssertLargeEnoughAsync(reveal);
        await CheckAsync(page, "a card before turning");

        await reveal.FocusAsync();
        await page.Keyboard.PressAsync("Enter");
        await Assertions.Expect(page.Locator(".card-back")).ToBeFocusedAsync();
        await Assertions.Expect(page.Locator(".learn-card")).ToContainTextAsync(FirstBack);
        await CheckAsync(page, "a turned card");
        foreach (var rate in await page.Locator(".card-rate").AllAsync())
        {
            await AssertLargeEnoughAsync(rate);
        }

        var again = page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Nochmal" });
        await again.FocusAsync();
        await page.Keyboard.PressAsync("Enter");
        await Assertions.Expect(page.Locator(".learn-card > [role=alert]")).ToContainTextAsync("Deine Bewertung ist nicht angekommen.");
        await Assertions.Expect(again).ToBeFocusedAsync();
        await Assertions.Expect(page.Locator(".learn-card")).ToContainTextAsync(FirstBack);
        await CheckAsync(page, "a rating that failed");

        await page.Keyboard.PressAsync("Enter");
        var front = page.Locator("#card-front-heading");
        await Assertions.Expect(front).ToBeFocusedAsync();
        await Assertions.Expect(page.Locator(".learn-card")).ToContainTextAsync(Material.LongWord);
        Assert.Equal(sent[0], sent[1]);

        await RateAsync(page, "Gut");
        await Assertions.Expect(page.Locator(".learn-card")).ToContainTextAsync("Wo läuft die Lichtreaktion ab?");
        await Assertions.Expect(front).ToBeFocusedAsync();
        await RateAsync(page, "Leicht");

        var done = page.Locator("#cards-done-heading");
        await Assertions.Expect(done).ToHaveTextAsync("Runde geschafft.");
        await Assertions.Expect(done).ToBeFocusedAsync();
        await CheckAsync(page, "a finished round");
        Assert.Equal(4, sent.Count);

        await page.Keyboard.PressAsync("Tab");
        await page.Keyboard.PressAsync("Enter");
        await Assertions.Expect(done).ToHaveTextAsync("Alles erledigt.");
        await Assertions.Expect(done).ToBeFocusedAsync();
        await CheckAsync(page, "nothing due");
    }

    // #445: one review, then only new cards are left and the limit holds them back
    [Theory]
    [InlineData(SmallestPhone)]
    [InlineData(WebShell.DesktopWidth)]
    public async Task NewCardLimitReached_SaysSo_WithTheKeyboardOnly(int width)
    {
        await using var open = await shell.OpenSignedInAsync(Path, width, prepare: async browser =>
        {
            var asked = 0;
            await AnswerCardsAsync(browser);
            await browser.RouteAsync("**/api/flashcards/cards/today*", route => FulfillAsync(route, new
            {
                cards = asked++ == 0 ? new[] { Card(1, "Wo läuft die Lichtreaktion ab?", FirstBack) } : [],
                remainingDue = 5,
                newCardLimitReached = true,
                masteryAvailable = true,
            }));
        });
        var page = open.Page;
        await RateAsync(page, "Gut");
        await Assertions.Expect(page.Locator("#cards-done-heading")).ToBeFocusedAsync();
        await page.Keyboard.PressAsync("Tab");
        await page.Keyboard.PressAsync("Enter");

        var done = page.Locator("#cards-done-heading");
        await Assertions.Expect(done).ToHaveTextAsync("Für heute genug.");
        await Assertions.Expect(done).ToBeFocusedAsync();
        await Assertions.Expect(page.Locator(".cards-done")).ToContainTextAsync("Du hast die neuen Karten für heute geschafft.");
        await Assertions.Expect(page.Locator(".cards-done button")).ToHaveCountAsync(0);
        await CheckAsync(page, $"the limit of new cards, {width} px wide");
        var plan = page.Locator(".cards-done a");
        await AssertLargeEnoughAsync(plan);
        await page.Keyboard.PressAsync("Tab");
        await Assertions.Expect(plan).ToBeFocusedAsync();
    }

    // Question, answer and rating stand together above the bar at the bottom
    [Theory]
    [InlineData(375, 812)]
    [InlineData(1280, 720)]
    public async Task TurnedCard_ShowsTheRating_WithoutScrolling(int width, int height)
    {
        await using var open = await shell.OpenSignedInAsync(Path, width, prepare: browser => AnswerCardsAsync(browser));
        var page = open.Page;
        await page.SetViewportSizeAsync(width, height);
        await page.Locator(".card-reveal").ClickAsync();
        await Assertions.Expect(page.Locator(".card-back")).ToBeFocusedAsync();

        await Assertions.Expect(page.Locator(".card-question")).ToBeInViewportAsync(new() { Ratio = 1 });
        await Assertions.Expect(page.Locator(".card-rating")).ToBeInViewportAsync(new() { Ratio = 1 });
        var covered = await page.Locator(".card-rate").Last.EvaluateAsync<bool>(
            "rate => { const box = rate.getBoundingClientRect(); return !rate.contains(document.elementFromPoint(box.x + box.width / 2, box.bottom - 2)); }");
        Assert.False(covered, "The bar covers the rating.");
    }

    [Fact]
    public async Task TopicWithoutCards_LeadsToPractice()
    {
        await using var open = await shell.OpenSignedInAsync($"/themen/{Material.TopicId}/karten/lernen", SmallestPhone, prepare: async browser =>
        {
            await Material.AnswerAsync(browser, documents: [new[] { Material.Document("Ready") }], topics: [Material.Topics]);
            await browser.RouteAsync("**/api/flashcards/cards/today*", route => FulfillAsync(route, new
            {
                cards = Array.Empty<object>(),
                remainingDue = 0,
                newCardLimitReached = false,
                masteryAvailable = true,
            }));
            await AnswerCountsAsync(browser);
        });

        await Assertions.Expect(open.Page.Locator("#cards-done-heading")).ToHaveTextAsync("Zu diesem Thema gibt es noch keine Karten.");
        var practice = open.Page.Locator(".cards-done").GetByRole(AriaRole.Link, new LocatorGetByRoleOptions { Name = "Üben" });
        await AssertLargeEnoughAsync(practice);
        await CheckAsync(open.Page, "a topic without cards");
    }

    [Fact]
    public async Task Start_LeadsToTheCards()
    {
        await using var open = await shell.OpenSignedInAsync("/", SmallestPhone, prepare: async browser =>
        {
            await Material.AnswerPlanAsync(browser, Material.Plan());
            await AnswerCardsAsync(browser, rounds: 2);
        });

        await open.Page.GetByRole(AriaRole.Link, new PageGetByRoleOptions { Name = "Karten lernen" }).PressAsync("Enter");

        await Assertions.Expect(open.Page.Locator("h1")).ToHaveTextAsync("Karten lernen");
        await Assertions.Expect(open.Page.Locator(".card-reveal")).ToBeVisibleAsync();
    }

    private static Task AnswerCountsAsync(IPage page, params object[] topics) =>
        page.RouteAsync("**/api/flashcards/cards/counts", route => FulfillAsync(route, new { topics }));

    private static async Task RateAsync(IPage page, string rating)
    {
        await page.Locator(".card-reveal").PressAsync("Enter");
        await page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = rating, Exact = true }).PressAsync("Enter");
    }

    internal static object Card(int id, string front, string back) => new
    {
        id = new Guid(id, 0, 0, new byte[8]),
        topicId = Material.TopicId,
        front,
        back,
        pairId = (Guid?)null,
        dueOn = (string?)null,
        nextReviewNumber = 1,
        suspended = false,
        explanation = "Dort sitzt das Chlorophyll.",
        source = (object?)null,
        origin = "generated",
        textChanged = false,
    };

    private static Task FulfillAsync(IRoute route, object body) => route.FulfillAsync(new RouteFulfillOptions
    {
        Status = 200,
        ContentType = "application/json",
        Body = JsonSerializer.Serialize(body),
    });

    private static async Task CheckAsync(IPage page, string state)
    {
        var overflow = await page.EvaluateAsync<int>("() => document.documentElement.scrollWidth - document.documentElement.clientWidth");
        Assert.True(overflow <= 0, $"The page scrolls {overflow} px sideways with {state}.");
        await AxeScan.AssertNoViolationsAsync(page, $"{Path} with {state} at {SmallestPhone} px");
    }

    private static async Task AssertLargeEnoughAsync(ILocator target)
    {
        var box = await target.BoundingBoxAsync();
        Assert.NotNull(box);
        Assert.True(box.Height >= SmallestTarget && box.Width >= SmallestTarget, $"The target is {box.Width} x {box.Height} px.");
    }
}