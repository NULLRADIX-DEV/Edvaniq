using System.Text.Json;

using Microsoft.Playwright;

namespace Edvaniq.Web.AccessibilityTests;

// #567: the numbers on Home and what opens below them
public sealed class HomeNumbersPageTests(WebShell shell)
{
    private const int SmallestPhone = 320;

    [Theory]
    [InlineData(WebShell.PhoneWidth)]
    [InlineData(WebShell.DesktopWidth)]
    public async Task StudyTime_ShowsAtOnce_TheRestOpensByKeyboard(int width)
    {
        await using var open = await OpenHomeAsync(width, Numbers());
        var page = open.Page;
        var toggle = page.Locator(".numbers-toggle");
        await Assertions.Expect(page.Locator(".numbers-time [aria-hidden]")).ToHaveTextAsync("Lernzeit: heute 25 Min., Woche 2 Std. 10 Min.");
        await Assertions.Expect(page.Locator(".numbers-values")).ToHaveCountAsync(0);
        await Assertions.Expect(page.Locator(".weaknesses")).ToBeHiddenAsync();
        await AssertLargeEnoughAsync(toggle);
        await CheckAsync(page, "the numbers closed", width);

        await toggle.PressAsync("Enter");

        await Assertions.Expect(toggle).ToHaveAttributeAsync("aria-expanded", "true");
        await Assertions.Expect(toggle).ToBeFocusedAsync();
        await Assertions.Expect(page.Locator(".numbers-values dd")).ToHaveTextAsync(["10", "70 %"]);
        await Assertions.Expect(page.Locator(".number-topic")).ToHaveCountAsync(2);
        await Assertions.Expect(page.Locator(".weakness-link")).ToBeVisibleAsync();
        foreach (var target in await page.Locator(".numbers a, .numbers button").AllAsync())
        {
            await AssertLargeEnoughAsync(target);
        }

        await CheckAsync(page, "the numbers open", width);

        await toggle.PressAsync("Space");
        await Assertions.Expect(page.Locator(".weaknesses")).ToBeHiddenAsync();
    }

    // The button of the first section must not lie under the link of the cards
    [Theory]
    [InlineData(SmallestPhone)]
    [InlineData(WebShell.PhoneWidth)]
    [InlineData(WebShell.DesktopWidth)]
    public async Task Button_StaysClearOfTheCardsAbove(int width)
    {
        await using var open = await OpenHomeAsync(width, Numbers());
        var cards = await open.Page.Locator(".due-cards a").BoundingBoxAsync();
        var toggle = await open.Page.Locator(".numbers-toggle").BoundingBoxAsync();

        Assert.True(toggle!.Y >= cards!.Y + cards.Height, $"The button starts at {toggle.Y} px, the link ends at {cards.Y + cards.Height} px.");
    }

    // A54: the weaknesses stay in reach, there is nothing to open
    [Fact]
    public async Task WithoutLearningEngine_TheStudyTimeStays_AndTheRetryBringsTheRest()
    {
        var fails = true;
        await using var open = await OpenHomeAsync(SmallestPhone, Numbers(), route => FulfillAsync(route, Numbers(withLearning: !fails)));
        var page = open.Page;
        await Assertions.Expect(page.Locator(".numbers-status")).ToContainTextAsync("Deine Antworten und Themen ließen sich gerade nicht laden.");
        await Assertions.Expect(page.Locator(".numbers-time")).ToBeVisibleAsync();
        await Assertions.Expect(page.Locator(".weakness-link")).ToBeVisibleAsync();
        var retry = page.Locator(".numbers .state-actions button");
        await AssertLargeEnoughAsync(retry);
        await CheckAsync(page, "numbers missing", SmallestPhone);

        fails = false;
        await retry.PressAsync("Enter");

        await Assertions.Expect(page.Locator(".numbers-toggle")).ToBeVisibleAsync();
        await Assertions.Expect(retry).ToHaveCountAsync(0);
    }

    [Fact]
    public async Task NothingLearned_SaysHowTheNumbersComeAbout()
    {
        await using var open = await OpenHomeAsync(WebShell.PhoneWidth, NothingYet());

        await Assertions.Expect(open.Page.Locator(".numbers-empty")).ToHaveTextAsync("Sobald du lernst, siehst du hier deine Lernzeit, deine beantworteten Fragen und deine stärksten Themen.");
        await CheckAsync(open.Page, "nothing learned", WebShell.PhoneWidth);
    }

    [Fact]
    public async Task LargeText_StaysInside_At320()
    {
        await using var open = await OpenHomeAsync(SmallestPhone, Numbers(todaySeconds: 11 * 3600 + 3540, weekSeconds: 12 * 3600 + 600));
        await open.Page.EvaluateAsync("() => { document.documentElement.style.fontSize = '200%'; }");
        await ReflowTests.AssertFitsAsync(open.Page, "Home with large text");

        await OpenNumbersAsync(open.Page);

        await Assertions.Expect(open.Page.Locator(".number-topic")).ToHaveCountAsync(2);
        await ReflowTests.AssertFitsAsync(open.Page, "the numbers open with large text");
    }

    // One topic going well and one left to practise, the way the gateway answers
    internal static object Numbers(int todaySeconds = 1500, int weekSeconds = 7800, bool withLearning = true) => new
    {
        activeTime = new { todaySeconds, weekSeconds },
        learning = !withLearning ? null : new
        {
            answeredQuestions = 10,
            accuracyPercent = 70,
            strongest = new[] { new { topicId = Material.LightReactionId, mastery = 85, state = "secure" } },
            weakest = new[] { new { topicId = Material.LongWordTopicId, mastery = 55, state = "building" } },
        },
    };

    internal static object NothingYet() => new
    {
        activeTime = new { todaySeconds = 0, weekSeconds = 0 },
        learning = new { answeredQuestions = 0, accuracyPercent = (int?)null, strongest = Array.Empty<object>(), weakest = Array.Empty<object>() },
    };

    internal static Task AnswerAsync(IPage page, object numbers) => page.RouteAsync("**/api/statistics", route => FulfillAsync(route, numbers));

    // The weaknesses show only with the numbers open
    internal static async Task OpenNumbersAsync(IPage page)
    {
        await page.Locator(".numbers-toggle").PressAsync("Enter");
        await Assertions.Expect(page.Locator(".numbers-toggle")).ToHaveAttributeAsync("aria-expanded", "true");
    }

    private Task<ShellPage> OpenHomeAsync(int width, object numbers, Func<IRoute, Task>? answer = null) =>
        shell.OpenSignedInAsync("/", width, prepare: async browser =>
        {
            await Material.AnswerPlanAsync(browser, Material.Plan());
            await DueCardsPageTests.AnswerWeaknessAsync(browser);
            await browser.RouteAsync("**/api/statistics", answer ?? (route => FulfillAsync(route, numbers)));
        });

    private static Task FulfillAsync(IRoute route, object body) =>
        route.FulfillAsync(new RouteFulfillOptions { ContentType = "application/json", Body = JsonSerializer.Serialize(body, JsonSerializerOptions.Web) });

    private static async Task CheckAsync(IPage page, string state, int width)
    {
        await ReflowTests.AssertFitsAsync(page, $"Home with {state} at {width} px");
        await AxeScan.AssertNoViolationsAsync(page, $"Home with {state} at {width} px");
    }

    private static async Task AssertLargeEnoughAsync(ILocator target)
    {
        var box = await target.BoundingBoxAsync();
        Assert.True(box is { Height: >= 44, Width: >= 44 }, $"A target is {box?.Width} x {box?.Height} px.");
    }
}