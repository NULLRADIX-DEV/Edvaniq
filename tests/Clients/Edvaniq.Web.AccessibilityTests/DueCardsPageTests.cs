using System.Text.Json;

using Microsoft.Playwright;

namespace Edvaniq.Web.AccessibilityTests;

// #460: the due cards on Home, on a phone and on a desktop
public sealed class DueCardsPageTests(WebShell shell)
{
    private const int SmallestPhone = 320;

    // WCAG 2.5.5 asks for 44 CSS pixels.
    private const float SmallestTarget = 44;

    public static TheoryData<int, int, bool, string, string> States => new()
    {
        { 1, 0, true, "Heute kannst du 1 Karte lernen.", "Karten lernen" },
        { 12, 28, true, "Insgesamt sind 40 fällig, der Rest bleibt für später.", "Karten lernen" },
        { 0, 7, true, "Für heute genug.", "Karten lernen" },
        { 0, 0, true, "Gerade ist keine Karte fällig.", "Karten ansehen" },
        { 0, 0, false, "Du hast noch keine Karten.", "Karten erstellen" },
    };

    [Theory]
    [MemberData(nameof(States))]
    public async Task EveryState_NamesTheNextStep_OnPhoneAndDesktop(int cards, int remaining, bool any, string says, string step)
    {
        await using var open = await OpenHomeAsync(SmallestPhone, async browser =>
        {
            await browser.RouteAsync("**/api/flashcards/cards/today", route => FulfillAsync(route, Today(cards, remaining)));
            await browser.RouteAsync("**/api/flashcards/cards/counts", route => FulfillAsync(route, new
            {
                topics = any ? new object[] { new { topicId = Material.TopicId, cards = 4, suspended = 0, mistakes = 0 } } : [],
            }));
        });
        var page = open.Page;
        await Assertions.Expect(page.Locator(".due-cards")).ToContainTextAsync(says);
        var link = page.Locator(".due-cards a");
        await Assertions.Expect(link).ToHaveTextAsync(step);
        await AssertLargeEnoughAsync(link);
        await CheckAsync(page, says, SmallestPhone);

        await page.SetViewportSizeAsync(WebShell.DesktopWidth, 800);
        await CheckAsync(page, says, WebShell.DesktopWidth);
    }

    // The list below must not jump, neither with the answer nor with the failure
    [Theory]
    [InlineData(SmallestPhone, false)]
    [InlineData(SmallestPhone, true)]
    [InlineData(WebShell.DesktopWidth, false)]
    [InlineData(WebShell.DesktopWidth, true)]
    public async Task Weaknesses_StandStill_WhileTheCardsLoad(int width, bool fails)
    {
        // Opening a page waits for its calls, so the held one starts on the way from another page
        var held = new TaskCompletionSource<IRoute>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var open = await OpenHomeAsync(
            width, browser => browser.RouteAsync("**/api/flashcards/cards/today", held.SetResult), from: "/datenschutz");
        var page = open.Page;
        await page.Locator(".shell-brand").ClickAsync();
        await Assertions.Expect(page.Locator(".plan-block")).ToHaveCountAsync(3);
        await Assertions.Expect(page.Locator(".weakness-link")).ToBeVisibleAsync();
        await Assertions.Expect(page.Locator(".due-cards .loading")).ToBeVisibleAsync();
        var before = await TopOfWeaknessesAsync(page);

        var route = await held.Task.WaitAsync(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken);
        await (fails ? FailAsync(route) : FulfillAsync(route, Today(cards: 12, remaining: 28)));

        await Assertions.Expect(page.Locator(fails ? ".due-cards button" : ".due-cards a")).ToBeVisibleAsync();
        Assert.Equal(before, await TopOfWeaknessesAsync(page), 0.5);
    }

    [Fact]
    public async Task Failure_ReadsWell_AndTheRetryBringsTheCards()
    {
        var fails = true;
        await using var open = await OpenHomeAsync(SmallestPhone, browser => browser.RouteAsync("**/api/flashcards/cards/today", route =>
            fails ? FailAsync(route) : FulfillAsync(route, Today(cards: 2, remaining: 0))));
        var page = open.Page;
        await Assertions.Expect(page.Locator(".due-cards-status")).ToContainTextAsync("Deine Karten ließen sich gerade nicht laden.");
        var retry = page.Locator(".due-cards button");
        await AssertLargeEnoughAsync(retry);
        await CheckAsync(page, "a failure", SmallestPhone);

        fails = false;
        await retry.PressAsync("Enter");

        await Assertions.Expect(page.Locator(".due-cards-count")).ToHaveTextAsync("Heute kannst du 2 Karten lernen.");
        await Assertions.Expect(page.Locator("main h1")).ToBeFocusedAsync();
    }

    internal static object Today(int cards, int remaining) => new
    {
        cards = Enumerable.Range(1, cards).Select(id => LearnCardsPageTests.Card(id, "Wo läuft die Lichtreaktion ab?", "In der Thylakoidmembran.")).ToArray(),
        remainingDue = remaining,
        newCardLimitReached = false,
        masteryAvailable = true,
    };

    internal static Task AnswerWeaknessAsync(IPage page) => page.RouteAsync("**/api/learningengine/mastery", route => FulfillAsync(route, new
    {
        ruleVersion = 2,
        topics = new[] { new { topicId = Material.TopicId, mastery = 30, state = "weakness", lastAnswerId = (Guid?)null } },
    }));

    // Flashcards is gone, for every call
    internal static Task FailAsync(IPage page) => page.RouteAsync("**/api/flashcards/**", FailAsync);

    private static Task FailAsync(IRoute route) => route.FulfillAsync(new RouteFulfillOptions
    {
        Status = 503,
        ContentType = "application/problem+json",
        Body = """{"status":503,"traceId":"4bf92f3577b34da6a3ce929d0e0e4736"}""",
    });

    private Task<ShellPage> OpenHomeAsync(int width, Func<IPage, Task> prepare, string from = "/") => shell.OpenSignedInAsync(from, width, prepare: async browser =>
    {
        await Material.AnswerPlanAsync(browser, Material.Plan());
        await AnswerWeaknessAsync(browser);
        await prepare(browser);
    });

    private static Task FulfillAsync(IRoute route, object body) =>
        route.FulfillAsync(new RouteFulfillOptions { ContentType = "application/json", Body = JsonSerializer.Serialize(body, JsonSerializerOptions.Web) });

    private static Task<double> TopOfWeaknessesAsync(IPage page) =>
        page.Locator("#weaknesses-heading").EvaluateAsync<double>("e => e.getBoundingClientRect().top + window.scrollY");

    private static async Task CheckAsync(IPage page, string state, int width)
    {
        var overflow = await page.EvaluateAsync<int>("() => document.documentElement.scrollWidth - document.documentElement.clientWidth");
        Assert.True(overflow <= 0, $"The page scrolls {overflow} px sideways with {state} at {width} px.");
        await AxeScan.AssertNoViolationsAsync(page, $"/ with {state} at {width} px");
    }

    private static async Task AssertLargeEnoughAsync(ILocator target)
    {
        var box = await target.BoundingBoxAsync();
        Assert.True(box is { Height: >= SmallestTarget, Width: >= SmallestTarget }, $"The target is {box?.Width} x {box?.Height} px.");
    }
}