using System.Text.Json;

using Microsoft.Playwright;

namespace Edvaniq.Web.AccessibilityTests;

// #451: after a wrong answer the question can be kept as a card, wherever questions are answered
public sealed class SaveAsCardPageTests(WebShell shell)
{
    // WCAG 2.5.5 asks for 44 CSS pixels
    private const float SmallestTarget = 44;

    private static readonly string Topic = $"/themen/{Material.TopicId}";

    public static TheoryData<string, int> Flows
    {
        get
        {
            var flows = new TheoryData<string, int>();
            foreach (var flow in new[] { "practice", "block quiz", "new topic", "session" })
            {
                flows.Add(flow, WebShell.PhoneWidth);
            }

            flows.Add("practice", 320);
            flows.Add("practice", WebShell.DesktopWidth);
            return flows;
        }
    }

    [Theory]
    [MemberData(nameof(Flows))]
    public async Task WrongAnswer_BecomesACard_WithTheKeyboardOnly(string flow, int width)
    {
        List<string> answered = [], saved = [];
        await using var shown = await OpenAsync(flow, width, answered, saved);
        var page = shown.Page;
        var status = page.Locator(".save-card [role=status]");
        await AnswerWrongAsync(page);
        await Assertions.Expect(page.Locator(".save-card-button")).ToHaveTextAsync("Als Karte speichern");
        await AssertCleanAsync(page, $"{flow} answered wrong", width);
        await AssertLargeEnoughAsync(page.Locator(".save-card-button"));

        await TabToAsync(page, ".save-card-button");
        await page.Keyboard.PressAsync("Enter");

        await Assertions.Expect(status).ToHaveTextAsync("Die Frage ist jetzt eine Karte. Du findest sie unter „Karten“.");
        var button = page.Locator(".save-card-button");
        await Assertions.Expect(button).ToHaveTextAsync("Als Karte gespeichert");
        await Assertions.Expect(button).ToBeFocusedAsync();
        await page.Keyboard.PressAsync("Enter");
        await AssertCleanAsync(page, $"{flow} saved as a card", width);
        await TabToAsync(page, ".quiz-feedback ~ .quiz-actions button");
        Assert.Equal(answered, saved);
        Assert.Single(saved);
    }

    [Fact]
    public async Task RightAnswer_OffersNoCard()
    {
        await using var shown = await OpenAsync("practice", WebShell.PhoneWidth, [], []);
        await shown.Page.GetByLabel("In den Thylakoiden").CheckAsync();
        await shown.Page.Locator("button[type=submit]").ClickAsync();

        await Assertions.Expect(shown.Page.Locator("#feedback-heading")).ToContainTextAsync("Richtig!");
        await Assertions.Expect(shown.Page.Locator(".save-card")).ToHaveCountAsync(0);
    }

    [Fact]
    public async Task LostOnTheWay_SaysSo_AndCanBeSentAgain()
    {
        List<string> answered = [], saved = [];
        await using var shown = await OpenAsync("practice", WebShell.PhoneWidth, answered, saved, failFirst: true);
        var page = shown.Page;
        await AnswerWrongAsync(page);
        var button = page.Locator(".save-card-button");

        await button.ClickAsync();

        await Assertions.Expect(page.Locator(".save-card [role=status]")).ToContainTextAsync("Die Karte wurde nicht gespeichert.");
        await Assertions.Expect(button).ToHaveTextAsync("Erneut versuchen");
        await AssertCleanAsync(page, "practice with a lost card", WebShell.PhoneWidth);

        await button.ClickAsync();

        await Assertions.Expect(button).ToHaveTextAsync("Als Karte gespeichert");
        Assert.Equal([answered[0], answered[0]], saved);
    }

    // The attempt's id is the answer's id at Flashcards
    private async Task<ShellPage> OpenAsync(string flow, int width, List<string> answered, List<string> saved, bool failFirst = false)
    {
        var path = flow switch
        {
            "practice" => $"{Topic}/ueben",
            "block quiz" => $"{Topic}/quiz/{Material.BlockId}",
            "new topic" => $"{Topic}/einheit",
            _ => $"/lernen/{Material.BlockId}",
        };
        var shown = await shell.OpenSignedInAsync(path, width, prepare: async browser =>
        {
            await (flow switch
            {
                "practice" => Material.AnswerQuizAsync(browser),
                "block quiz" => Material.AnswerBlockQuizAsync(browser, []),
                "new topic" => Material.AnswerNewTopicUnitAsync(browser, pool: true, [], []),
                _ => AnswerSessionAsync(browser),
            });
            await browser.RouteAsync("**/api/assessment/attempts/*/answer", route =>
            {
                answered.Add(route.Request.Url.Split('/')[^2]);
                return route.FallbackAsync();
            });
            await browser.RouteAsync("**/api/flashcards/cards/from-answer", route =>
            {
                saved.Add(JsonDocument.Parse(route.Request.PostData!).RootElement.GetProperty("answerId").GetString()!);
                return failFirst && saved.Count == 1
                    ? route.AbortAsync("internetdisconnected")
                    : route.FulfillAsync(new RouteFulfillOptions
                    {
                        Status = 201,
                        ContentType = "application/json",
                        Body = """{"card":{},"alreadySaved":false}""",
                    });
            });
        });
        if (flow is "new topic" or "session")
        {
            await shown.Page.Locator(".unit-actions button").ClickAsync();
        }

        await Assertions.Expect(shown.Page.Locator("legend")).ToContainTextAsync("Wo findet die Lichtreaktion statt?");
        return shown;
    }

    private static async Task AnswerSessionAsync(IPage browser)
    {
        await Material.AnswerPlanAsync(browser, Material.Plan());
        await Material.AnswerSessionAsync(browser, [], []);
    }

    private static async Task AnswerWrongAsync(IPage page)
    {
        await page.Locator("#option-0").CheckAsync();
        await page.Locator("button[type=submit]").ClickAsync();
        await Assertions.Expect(page.Locator("#feedback-heading")).ToContainTextAsync("Diesmal nicht richtig.");
    }

    private static async Task AssertCleanAsync(IPage page, string state, int width)
    {
        var overflow = await page.EvaluateAsync<int>("() => document.documentElement.scrollWidth - document.documentElement.clientWidth");
        Assert.True(overflow <= 0, $"The page scrolls {overflow} px sideways ({state}).");
        await AxeScan.AssertNoViolationsAsync(page, $"{state} at {width} px");
    }

    private static async Task AssertLargeEnoughAsync(ILocator target)
    {
        var box = await target.BoundingBoxAsync();
        Assert.NotNull(box);
        Assert.True(box.Height >= SmallestTarget, $"The target is {box.Height} px high.");
    }

    // Presses Tab until the element has the focus, at most 30 times
    private static async Task TabToAsync(IPage page, string selector)
    {
        for (var i = 0; i < 30; i++)
        {
            if (await page.Locator(selector).EvaluateAsync<bool>("element => element === document.activeElement"))
            {
                return;
            }

            await page.Keyboard.PressAsync("Tab");
        }

        Assert.Fail($"Tab never reached {selector}.");
    }
}